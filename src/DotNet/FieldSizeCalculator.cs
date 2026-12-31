// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using dnlib.PE;

namespace dnlib.DotNet {
	/// <summary>
	/// Calculates the size of a field. The fields of a struct get the same offsets as in the runtime (coreclr's
	/// classlayoutinfo.cpp and methodtablebuilder.cpp).
	/// </summary>
	sealed class FieldSizeCalculator {
		// Many types can share the same fields, and a generic struct can have a field of a bigger instance of itself
		const int maxDepth = 100, maxTypes = 1000, maxFields = 10000;

		readonly uint ptrSize;
		readonly Machine machine;
		// The non-generic structs that have been checked. The value is null if the size isn't known.
		readonly Dictionary<TypeDef, Layout?> layouts = [];
		int typesLeft = maxTypes, fieldsLeft = maxFields;
		ModuleDef? lastModule;
		bool lastModuleIsReferenceAssembly;

		// The generic arguments of a struct. They can use the generic arguments of the struct that has the field (Parent).
		sealed class GenericArgs(IList<TypeSig> args, GenericArgs? parent) {
			public readonly IList<TypeSig> Args = args;
			public readonly GenericArgs? Parent = parent;
		}

		struct Layout {
			public uint Size, Alignment;
			// .NET Framework's size of a struct can be different if it has a field of another struct
			public uint FrameworkSize, FrameworkAlignment;
			public bool IsFrameworkSequential;
			public bool HasReferences;
			// Auto layout: it's before all structs. Includes enums and references.
			public bool IsPrimitive;
			public bool IsEnum;
			// The offset in the struct that has the field, only used if it has explicit layout
			public uint Offset;

			public static Layout CreatePrimitive(uint size) => new() {
				Size = size,
				Alignment = size,
				FrameworkSize = size,
				FrameworkAlignment = size,
				IsFrameworkSequential = true,
				IsPrimitive = true,
			};
		}

		FieldSizeCalculator(int ptrSize, Machine machine) {
			this.ptrSize = (uint)ptrSize;
			this.machine = machine;
		}

		/// <summary>
		/// Gets the size of a field
		/// </summary>
		/// <param name="type">Type of the field</param>
		/// <param name="ptrSize">Size of a pointer</param>
		/// <param name="module">The module that has the field or <c>null</c></param>
		/// <param name="size">Updated with the size in .NET</param>
		/// <param name="maxSize">Updated with the bigger one of the sizes in .NET and .NET Framework. It can be a few
		/// bytes too big.</param>
		/// <returns><c>false</c> if the size isn't known, eg. it's a reference type or a type can't be resolved</returns>
		public static bool TryGetSize(TypeSig? type, int ptrSize, ModuleDef? module, out uint size, out uint maxSize) {
			size = maxSize = 0;
			type = type.RemovePinnedAndModifiers();
			if (type is null)
				return false;

			int primitiveSize = type.ElementType.GetPrimitiveSize(ptrSize);
			if (primitiveSize >= 0) {
				size = maxSize = (uint)primitiveSize;
				return true;
			}

			// The size of a reference isn't the size of its type. A signature can say that a struct is a class.
			var calculator = new FieldSizeCalculator(ptrSize, module?.Machine ?? Machine.AMD64);
			Layout layout;
			bool isKnown;
			if (type is ClassSig classSig)
				isKnown = calculator.TryGetStructLayout(classSig.TypeDefOrRef, null, 0, out layout);
			else {
				isKnown = calculator.TryGetLayout(type, null, 0, out layout) &&
					(type.ElementType is ElementType.ValueType or ElementType.TypedByRef || type is GenericInstSig { GenericType: ValueTypeSig });
			}
			if (!isKnown)
				return false;
			size = layout.Size;
			maxSize = Math.Max(size, layout.FrameworkSize);
			return true;
		}

		bool TryGetLayout(TypeSig? type, GenericArgs? genericArgs, int depth, out Layout layout) {
			layout = default;
			type = type.RemovePinnedAndModifiers();
			while (type is GenericVar genericVar) {
				if (genericArgs is null || genericVar.Number >= (uint)genericArgs.Args.Count)
					return false;
				type = genericArgs.Args[(int)genericVar.Number].RemovePinnedAndModifiers();
				genericArgs = genericArgs.Parent;
			}
			if (type is null)
				return false;

			int primitiveSize = type.ElementType.GetPrimitiveSize((int)ptrSize);
			if (primitiveSize > 0) {
				layout = Layout.CreatePrimitive((uint)primitiveSize);
				// .NET Framework uses auto layout if a sequential struct has a function pointer
				layout.IsFrameworkSequential = type.ElementType != ElementType.FnPtr;
				return true;
			}

			switch (type.ElementType) {
			case ElementType.String:
			case ElementType.Object:
			case ElementType.Class:
			case ElementType.SZArray:
			case ElementType.Array:
				layout = Layout.CreatePrimitive(ptrSize);
				layout.HasReferences = true;
				layout.IsFrameworkSequential = false;
				return true;

			case ElementType.ByRef:
				layout = Layout.CreatePrimitive(ptrSize);
				return true;

			case ElementType.TypedByRef:
				// It's a struct with two pointers
				layout = Layout.CreatePrimitive(ptrSize);
				layout.Size = layout.FrameworkSize = ptrSize * 2;
				layout.IsPrimitive = false;
				return true;

			case ElementType.ValueType:
				return TryGetStructLayout((type as ValueTypeSig)?.TypeDefOrRef, null, depth, out layout);

			case ElementType.GenericInst:
				var genericInst = (GenericInstSig)type;
				if (genericInst.GenericType is ValueTypeSig valueType)
					return TryGetStructLayout(valueType.TypeDefOrRef, new GenericArgs(genericInst.GenericArguments, genericArgs), depth, out layout);
				goto case ElementType.Class;

			default:
				return false;
			}
		}

		bool TryGetStructLayout(ITypeDefOrRef? type, GenericArgs? genericArgs, int depth, out Layout layout) {
			layout = default;
			var td = type as TypeDef ?? (type as TypeRef)?.Resolve();
			if (td is null || !td.IsValueType)
				return false;
			if (genericArgs is not null)
				return CalculateLayout(td, genericArgs, depth, out layout);

			if (layouts.TryGetValue(td, out var knownLayout)) {
				layout = knownLayout.GetValueOrDefault();
				return knownLayout is not null;
			}
			// Prevents an infinite loop: a struct with a field of its own type
			layouts.Add(td, null);
			if (!CalculateLayout(td, null, depth, out layout))
				return false;
			layouts[td] = layout;
			return true;
		}

		bool CalculateLayout(TypeDef td, GenericArgs? genericArgs, int depth, out Layout layout) {
			layout = default;
			bool isAuto = td.IsAutoLayout, isExplicit = td.IsExplicitLayout, isUnion = false;
			var classLayout = td.ClassLayout;
			if (td.IsExtendedLayout) {
				// .NET 11 or later. The size and packing size are ignored.
				classLayout = null;
				if (td.CustomAttributes.Find("System.Runtime.InteropServices.ExtendedLayoutAttribute") is not { ConstructorArguments: { Count: 1 } args } || args[0].Value is not (int and >= 0 and <= 1 and var kind))
					return false;
				isUnion = kind == 1;
			}
			// The size of this one depends on the CPU
			if (td.Name == "Vector`1" && td.Namespace == "System.Numerics")
				return false;
			uint classSize = classLayout?.ClassSize ?? 0;
			// The CLR ignores the size of a struct with auto layout, Mono doesn't
			bool hasClassSize = classSize != 0 && (!isAuto || td.Module is ModuleDefMD { IsReadLikeMono: true });
			uint packingSize = classLayout is null || classLayout.PackingSize == 0 ? uint.MaxValue : classLayout.PackingSize;

			var fields = new List<Layout>();
			bool isKnown = depth < maxDepth && --typesLeft >= 0;
			if (isKnown) {
				if (td.Module?.CorLibTypes.GetCorLibTypeSig(td) is { } corLibType && corLibType.ElementType != ElementType.Void) {
					if (!TryGetLayout(corLibType, null, depth + 1, out layout))
						return false;
					// A `valuetype System.Int32` field is still a struct
					layout.IsPrimitive = false;
					return true;
				}
				if (isAuto && td.IsEnum) {
					if (!TryGetLayout(td.GetEnumUnderlyingType(), null, depth + 1, out layout))
						return false;
					if (hasClassSize)
						layout.Size = Math.Max(layout.Size, classSize);
					layout.IsEnum = true;
					return true;
				}
				// The private fields of the structs in a reference assembly aren't the real ones
				isKnown = (hasClassSize || !IsReferenceAssembly(td.Module) || td.IsEnum) && TryGetFieldLayouts(td, genericArgs, depth, isExplicit, fields);
			}
			// The size in the ClassLayout is usually right. It's too small if the fields need more.
			if (!isKnown && !hasClassSize)
				return false;

			bool hasReferences = false, isFrameworkSequential = !isAuto && !isExplicit;
			foreach (var field in fields) {
				hasReferences |= field.HasReferences;
				isFrameworkSequential &= field.IsFrameworkSequential;
			}

			bool isKnownLength = TryGetInlineArrayLength(td, out uint length);
			ulong size;
			uint alignment;
			if (isAuto || (!isExplicit && hasReferences && isKnown)) {
				size = GetAutoSize(fields, hasReferences, length, out alignment);
				if (isAuto && hasClassSize)
					size = Math.Max(size, classSize);
			}
			else {
				size = GetSequentialOrExplicitSize(fields, isExplicit || isUnion, classSize, packingSize, isFramework: false, out alignment);
				// The GC needs it, also if the ClassLayout has a size
				if (hasReferences)
					size = AlignUp(size, ptrSize);
			}

			ulong frameworkSize;
			uint frameworkAlignment;
			if (isFrameworkSequential || isExplicit)
				frameworkSize = GetSequentialOrExplicitSize(fields, isExplicit || isUnion, classSize, packingSize, isFramework: true, out frameworkAlignment);
			else {
				frameworkSize = GetFrameworkAutoSize(fields);
				frameworkAlignment = ptrSize;
				// .NET Framework only ignores the size of a struct with auto layout if it has fields
				if (hasClassSize || (isKnown && fields.Count == 0))
					frameworkSize = Math.Max(frameworkSize, classSize);
			}

			if (!isKnownLength)
				size = ulong.MaxValue;
			else if (size <= int.MaxValue && frameworkSize <= int.MaxValue) {
				size *= length;
				frameworkSize *= length;
			}
			// The CLR doesn't load a type that is this big
			if (size > int.MaxValue) {
				if (!hasClassSize)
					return false;
				size = classSize;
			}
			if (frameworkSize > int.MaxValue)
				frameworkSize = size;

			layout.Size = (uint)size;
			layout.Alignment = hasReferences ? ptrSize : Math.Max(alignment, GetSpecialAlignment(td));
			layout.FrameworkSize = (uint)frameworkSize;
			layout.FrameworkAlignment = frameworkAlignment;
			layout.IsFrameworkSequential = isFrameworkSequential;
			layout.HasReferences = hasReferences;
			layout.IsPrimitive = layout.IsEnum = td.IsEnum;
			return true;
		}

		// Returns false if the size of a field isn't known. fields then has the other ones.
		bool TryGetFieldLayouts(TypeDef td, GenericArgs? genericArgs, int depth, bool isExplicit, List<Layout> layouts) {
			bool isKnown = true;
			var fields = td.Fields;
			int count = fields.Count;
			layouts.Capacity = Math.Max(0, Math.Min(count, fieldsLeft));
			for (int i = 0; i < count; i++) {
				if (--fieldsLeft < 0)
					return false;
				var field = fields[i];
				// The CLR ignores literal fields even if they're not static
				if (field is not null && (field.IsStatic || field.IsLiteral))
					continue;
				if (field is null || !TryGetLayout(field.FieldSig?.Type, genericArgs, depth + 1, out var layout) || (isExplicit && field.FieldOffset is null)) {
					isKnown = false;
					continue;
				}
				layout.Offset = isExplicit ? field.FieldOffset.GetValueOrDefault() : 0;
				layouts.Add(layout);
			}
			return isKnown;
		}

		static ulong GetSequentialOrExplicitSize(List<Layout> fields, bool useOffsets, uint classSize, uint packingSize, bool isFramework, out uint alignment) {
			ulong end = 0;
			alignment = 1;
			foreach (var field in fields) {
				uint fieldSize = isFramework ? field.FrameworkSize : field.Size;
				uint fieldAlignment = Math.Min(isFramework ? field.FrameworkAlignment : field.Alignment, packingSize);
				alignment = Math.Max(alignment, fieldAlignment);
				end = useOffsets ? Math.Max(end, (ulong)field.Offset + fieldSize) : AlignUp(end, fieldAlignment) + fieldSize;
			}
			// The size isn't aligned if the ClassLayout has a size, and that size is ignored if it's too small
			end = classSize != 0 ? Math.Max(end, classSize) : AlignUp(end, alignment);
			return Math.Max(end, 1);
		}

		// The biggest primitive fields are first and the structs are last. The size is the size of one element if it's an inline array.
		// See coreclr: vm/methodtablebuilder.cpp / PlaceInstanceFields()
		ulong GetAutoSize(List<Layout> fields, bool hasReferences, uint inlineArrayLength, out uint alignment) {
			ulong end = 0;
			alignment = 1;
			foreach (var field in fields) {
				if (field.IsPrimitive) {
					end += field.Size;
					alignment = Math.Max(alignment, ptrSize);
				}
			}
			foreach (var field in fields) {
				if (!field.IsPrimitive) {
					end = AlignUp(end, field.Alignment) + field.Size;
					alignment = Math.Max(alignment, field.Alignment);
				}
			}
			end = Math.Max(end, 1);
			if (end <= ptrSize)
				alignment = RoundUpToPowerOfTwo(end);
			else if (hasReferences)
				alignment = ptrSize;
			ulong size = AlignUp(end, alignment);
			// The runtime only stores the alignment if it isn't the default one, but the default one is calculated later with the size of
			// all elements. See coreclr: vm/methodtable.cpp / MethodTable::GetFieldAlignmentRequirement()
			if (alignment == Math.Min(end, ptrSize))
				alignment = (uint)Math.Min(size * inlineArrayLength, ptrSize);
			return size;
		}

		// Each struct (also an enum) starts at a multiple of the pointer size
		ulong GetFrameworkAutoSize(List<Layout> fields) {
			ulong primitivesEnd = 0, structsSize = 0;
			foreach (var field in fields) {
				if (field.IsPrimitive && !field.IsEnum)
					primitivesEnd += field.FrameworkSize;
				else
					structsSize += AlignUp(field.FrameworkSize, ptrSize);
			}
			ulong end = structsSize == 0 ? primitivesEnd : AlignUp(primitivesEnd, ptrSize) + structsSize;
			return AlignUp(Math.Max(end, 1), end <= ptrSize ? RoundUpToPowerOfTwo(end) : ptrSize);
		}

		// The same calculation as in the runtime: the alignment of an inline array can be 3, 5, 6 or 7
		static ulong AlignUp(ulong value, uint alignment) => (value + alignment - 1) & ~(ulong)(alignment - 1);

		// value is at most the pointer size
		static uint RoundUpToPowerOfTwo(ulong value) {
			uint result = 1;
			while (result < value)
				result *= 2;
			return result;
		}

		// The runtime aligns some types like the C compiler aligns its 128-bit integers and vectors
		uint GetSpecialAlignment(TypeDef td) {
			if (td.DeclaringType is not null || !td.DefinitionAssembly.IsCorLib())
				return 0;
			var name = UTF8String.ToSystemStringOrEmpty(td.Name);
			uint alignment = UTF8String.ToSystemStringOrEmpty(td.Namespace) switch {
				"System" => name is "Int128" or "UInt128" ? 16U : 0,
				"System.Numerics" => name == "Decimal128" ? 16U : 0,
				"System.Runtime.Intrinsics" => name switch {
					"Vector64`1" => 8,
					"Vector128`1" => 16,
					"Vector256`1" => 32,
					"Vector512`1" => 64,
					_ => 0,
				},
				_ => 0,
			};
			uint maxAlignment = machine.IsI386() || machine.IsAMD64() ? 64U : machine.Is64Bit() ? 16U : 8U;
			return Math.Min(alignment, maxAlignment);
		}

		bool IsReferenceAssembly(ModuleDef? module) {
			if (module is null)
				return false;
			if (module != lastModule) {
				lastModule = module;
				lastModuleIsReferenceAssembly = module.Assembly is { HasCustomAttributes: true } assembly &&
					assembly.CustomAttributes.Find("System.Runtime.CompilerServices.ReferenceAssemblyAttribute") is not null;
			}
			return lastModuleIsReferenceAssembly;
		}

		// The field of a struct with an InlineArrayAttribute is repeated (.NET 8 or later)
		static bool TryGetInlineArrayLength(TypeDef td, out uint length) {
			length = 1;
			if (!td.HasCustomAttributes)
				return true;
			var ca = td.CustomAttributes.Find("System.Runtime.CompilerServices.InlineArrayAttribute");
			if (ca is null)
				return true;
			if (ca.ConstructorArguments.Count != 1 || ca.ConstructorArguments[0].Value is not (int and > 0 and var value))
				return false;
			length = (uint)value;
			return true;
		}
	}
}
