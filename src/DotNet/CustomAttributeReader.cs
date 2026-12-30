// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Threading;
using dnlib.IO;

namespace dnlib.DotNet {
	/// <summary>
	/// Searches for a type according to custom attribute search rules: first try the
	/// current assembly, and if that fails, try mscorlib
	/// </summary>
	sealed class CAAssemblyRefFinder : IAssemblyRefFinder {
		readonly ModuleDef module;

		/// <summary>
		/// Not <c>null</c> if the type name was read from this module's metadata: it's then the name that the type had
		/// when the module was loaded. The type could've been renamed, moved or removed before the name was read.
		/// </summary>
		public ModuleDefMD? OriginalModule { get; }

		/// <summary>
		/// Set by the parser: the type had the name when the module was loaded, but it has been removed. <c>null</c> if the
		/// type wasn't removed.
		/// </summary>
		public TypeDef? RemovedType { get; set; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">The module to search first</param>
		/// <param name="isOriginalData"><c>true</c> if the type name was read from the module's metadata</param>
		public CAAssemblyRefFinder(ModuleDef module, bool isOriginalData = false) {
			this.module = module;
			OriginalModule = isOriginalData ? module as ModuleDefMD : null;
		}

		/// <inheritdoc/>
		public AssemblyRef FindAssemblyRef(TypeRef nonNestedTypeRef) {
			var modAsm = module.Assembly;

			if (OriginalModule?.FindOriginalTypeDef(nonNestedTypeRef) is not null)
				return GetCurrentAssemblyRef(modAsm);

			// Finding a type by name is slow if the module's type cache isn't enabled (all types are
			// checked) and this method is called once per type argument, eg. once per async method.
			// The common case is a type that's defined in this module, so check that first.
			if (IsOriginalTypeInModule(nonNestedTypeRef, modAsm))
				return GetCurrentAssemblyRef(modAsm);

			// It's the corlib type unless this module has a type with the same name: if it's not
			// a corlib type, the current assembly is returned whether or not the type is found.
			var corLibAsm = module.Context.AssemblyResolver.Resolve(module.CorLibTypes.AssemblyRef, module);
			if (corLibAsm is null) {
				// The CLR searches the core library if the module doesn't have the type
				bool isInModule = modAsm is not null ?
					HasName(modAsm.Find(nonNestedTypeRef, false, out var moduleForwarder), nonNestedTypeRef) || moduleForwarder is not null :
					HasName(module.Find(nonNestedTypeRef), nonNestedTypeRef);
				if (isInModule)
					return GetCurrentAssemblyRef(modAsm);
				// If the module has no assembly, it's a netmodule and the type can also be in another module of the assembly
				if (modAsm is null && module.CorLibTypes.GetCorLibTypeSig(nonNestedTypeRef.Namespace, nonNestedTypeRef.Name, module.CorLibTypes.AssemblyRef) is null)
					return AssemblyRef.CurrentAssembly;
				return module.CorLibTypes.AssemblyRef;
			}
			if (FindInCorLib(corLibAsm, nonNestedTypeRef) is not AssemblyRef typeAsmRef)
				return GetCurrentAssemblyRef(modAsm);

			if (modAsm is not null) {
				var type = modAsm.Find(nonNestedTypeRef, false, out var moduleForwarder);
				// If the user added a new type with the same name as a corelib type, don't return it,
				// only return the type if it is this module's original type.
				// The CLR also finds the assembly's type forwarders before the core library's types.
				if (type is TypeDefMD td && td.ReaderModule == module && HasName(td, nonNestedTypeRef) || moduleForwarder is not null)
					return GetCurrentAssemblyRef(modAsm);
			}
			else if (HasName(module.Find(nonNestedTypeRef), nonNestedTypeRef))
				return AssemblyRef.CurrentAssembly;

			return typeAsmRef;
		}

		/// <summary>
		/// The CLR searches for the whole name of a nested type: if the module has the enclosing type (eg. its own copy of
		/// a new core library type) but not the nested type, it's a type of the core library. Only call it if
		/// <see cref="FindAssemblyRef(TypeRef)"/> returned the module's assembly and if the module doesn't have the nested type.
		/// </summary>
		/// <param name="nonNestedTypeRef">The non-nested type</param>
		/// <param name="nestedTypeRef">The nested type</param>
		/// <returns>The assembly or <c>null</c> if it's not a core library type</returns>
		public AssemblyRef? FindNestedCorLibType(TypeRef nonNestedTypeRef, TypeRef nestedTypeRef) {
			// It's this module's type even if it was removed after the module was loaded
			if (OriginalModule?.FindOriginalTypeDef(nestedTypeRef) is not null)
				return null;
			var corLibAsm = module.Context.AssemblyResolver.Resolve(module.CorLibTypes.AssemblyRef, module);
			// If the module has no assembly, it's a netmodule and the type can also be in another module of the assembly
			if (corLibAsm is null && module.Assembly is null)
				return null;
			// If the core library isn't known: it's the only other assembly that is searched
			var asmRef = corLibAsm is null ? module.CorLibTypes.AssemblyRef : FindInCorLib(corLibAsm, nestedTypeRef);
			if (asmRef is null)
				return null;
			// It can also be in another module of the assembly, or in another assembly if the enclosing type is forwarded
			if (module.Assembly is AssemblyDef modAsm) {
				if (modAsm.Find(nestedTypeRef, false, out var forwarder) is not null || forwarder is not null)
					return null;
				// A type forwarder that was added after the module was loaded isn't used if the module had the enclosing type
				if (OriginalModule?.FindOriginalTypeDef(nonNestedTypeRef) is null) {
					modAsm.Find(nonNestedTypeRef, false, out forwarder);
					if (forwarder is not null)
						return null;
				}
			}
			else if (module.Find(nestedTypeRef) is not null)
				return null;
			return asmRef;
		}

		// Returns null if the core library doesn't have the type
		AssemblyRef? FindInCorLib(AssemblyDef corLibAsm, TypeRef typeRef) {
			if (corLibAsm.Find(typeRef, false, out var forwarder) is not null || forwarder is not null)
				return module.CorLibTypes.AssemblyRef;
			// If the module references a facade (System.Runtime), the CLR still searches the real core library. It
			// has types that the facade doesn't forward.
			var realCorLibAsm = module.CorLibTypes.Object.TypeRef?.Resolve()?.Module?.Assembly;
			if (realCorLibAsm is null || realCorLibAsm == corLibAsm || realCorLibAsm.Find(typeRef) is null)
				return null;
			return module.UpdateRowId(new AssemblyRefUser(realCorLibAsm));
		}

		// A type of the module that got the name after the module was loaded isn't the type of a name in the metadata
		bool HasName([NotNullWhen(true)] TypeDef? type, TypeRef nonNestedTypeRef) =>
			type is not null &&
			!(OriginalModule is not null && type is TypeDefMD td && td.ReaderModule == OriginalModule && !OriginalModule.HasOriginalName(td.OrigRid, nonNestedTypeRef));

		AssemblyRef GetCurrentAssemblyRef(AssemblyDef? modAsm) {
			if (modAsm is not null)
				return module.UpdateRowId(new AssemblyRefUser(modAsm));
			return AssemblyRef.CurrentAssembly;
		}

		// Returns true if one of this module's original types is still in the module's assembly
		// (or in the module if it has no assembly) and still has the name of nonNestedTypeRef
		bool IsOriginalTypeInModule(TypeRef nonNestedTypeRef, AssemblyDef? modAsm) {
			// The original names have already been checked
			if (OriginalModule is not null)
				return false;
			// If the type cache is enabled, the normal search is fast
			if (module is not ModuleDefMD readerModule || readerModule.EnableTypeDefFindCache)
				return false;
			return readerModule.FindTypeDefFast(nonNestedTypeRef, modAsm) is not null;
		}
	}

	/// <summary>
	/// Thrown by CustomAttributeReader when it fails to parse a custom attribute blob
	/// </summary>
	public class CABlobParserException : Exception {
		/// <summary>
		/// Default constructor
		/// </summary>
		public CABlobParserException() {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="message">Error message</param>
		public CABlobParserException(string message)
			: base(message) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="message">Error message</param>
		/// <param name="innerException">Other exception</param>
		public CABlobParserException(string message, Exception? innerException)
			: base(message, innerException) {
		}
	}

	/// <summary>
	/// The constructor of a generic attribute, shared by all attributes that use its row
	/// </summary>
	sealed class GenericAttributeConstructor {
		public MemberRef MemberRef { get; }

		sealed class ParameterType {
			public readonly TypeSig Type;
			public readonly TypeSig[] TypeArgs;
			public readonly TypeSig Result;
			public ParameterType(TypeSig type, TypeSig[] typeArgs, TypeSig result) {
				Type = type;
				TypeArgs = typeArgs;
				Result = result;
			}
		}
		readonly ParameterType?[] parameterTypes;

		public GenericAttributeConstructor(MemberRef memberRef) {
			MemberRef = memberRef;
			parameterTypes = new ParameterType?[memberRef.MethodSig?.Params.Count ?? 0];
		}

		/// <summary>
		/// Gets a parameter type without the attribute's generic parameters. The result is only created again if the user
		/// changed the constructor.
		/// </summary>
		public TypeSig? GetParameterType(int index, TypeSig? type, IList<TypeSig>? typeArgs) {
			if (type is null || typeArgs is null || !TypeHelper.ContainsGenericParameter(type) || (uint)index >= (uint)parameterTypes.Length)
				return GenericTypeArgsSubstitutor.Substitute(type, typeArgs);
			var info = parameterTypes[index];
			if (info is null || info.Type != type || !IsSame(info.TypeArgs, typeArgs)) {
				info = new ParameterType(type, [.. typeArgs], GenericTypeArgsSubstitutor.Substitute(type, typeArgs));
				Interlocked.Exchange(ref parameterTypes[index], info);
			}
			return info.Result;
		}

		static bool IsSame(TypeSig[] a, IList<TypeSig> b) {
			if (a.Length != b.Count)
				return false;
			for (int i = 0; i < a.Length; i++) {
				if (a[i] != b[i])
					return false;
			}
			return true;
		}
	}

	/// <summary>
	/// Reads custom attributes from the #Blob stream
	/// </summary>
	public struct CustomAttributeReader {
		readonly ModuleDef module;
		DataReader reader;
		readonly uint caBlobOffset;
		readonly uint startPosition;
		readonly GenericParamContext gpContext;
		RecursionCounter recursionCounter;
		bool verifyReadAllBytes;
		// true if the blob is in the module's metadata: its type names are the names the types had when the module was loaded
		readonly bool isOriginalData;
		// The last type name that was read is the name of a removed type (it could be an enum), and the type that has that
		// name now
		TypeDefMD? removedEnum;
		TypeSig? removedEnumReplacement;
		// true if the blob has the value of an enum whose type was changed: it can't be written again
		bool hasOldEnumValue;
		// true if such a value can't be converted to the new type
		bool isInvalidEnumValue;

		/// <summary>
		/// Reads a custom attribute
		/// </summary>
		/// <param name="readerModule">Reader module</param>
		/// <param name="ctor">Custom attribute constructor</param>
		/// <param name="offset">Offset of custom attribute in the #Blob stream</param>
		/// <returns>A new <see cref="CustomAttribute"/> instance</returns>
		public static CustomAttribute Read(ModuleDefMD readerModule, ICustomAttributeType? ctor, uint offset) => Read(readerModule, ctor, offset, new GenericParamContext());

		/// <summary>
		/// Reads a custom attribute
		/// </summary>
		/// <param name="readerModule">Reader module</param>
		/// <param name="ctor">Custom attribute constructor</param>
		/// <param name="offset">Offset of custom attribute in the #Blob stream</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="CustomAttribute"/> instance</returns>
		public static CustomAttribute Read(ModuleDefMD readerModule, ICustomAttributeType? ctor, uint offset, GenericParamContext gpContext) {
			var caReader = new CustomAttributeReader(readerModule, offset, gpContext);
			try {
				if (ctor is null)
					return caReader.CreateRaw(ctor);
				return caReader.Read(ctor);
			}
			catch (Exception ex) when (ex is CABlobParserException or IOException) {
				return caReader.CreateRaw(ctor);
			}
		}

		internal static CustomAttribute Read(ModuleDefMD readerModule, GenericAttributeConstructor ctor, uint offset) {
			var caReader = new CustomAttributeReader(readerModule, offset, new GenericParamContext());
			try {
				return caReader.Read(ctor.MemberRef, ctor);
			}
			catch (Exception ex) when (ex is CABlobParserException or IOException) {
				return caReader.CreateRaw(ctor.MemberRef);
			}
		}

		readonly CustomAttribute CreateRaw(ICustomAttributeType? ctor) => new(ctor, GetRawBlob()) { HasOldEnumValue = hasOldEnumValue };

		/// <summary>
		/// Reads a custom attribute
		/// </summary>
		/// <param name="module">Owner module</param>
		/// <param name="caBlob">CA blob</param>
		/// <param name="ctor">Custom attribute constructor</param>
		/// <returns>A new <see cref="CustomAttribute"/> instance</returns>
		public static CustomAttribute Read(ModuleDef module, byte[] caBlob, ICustomAttributeType? ctor) =>
			Read(module, ByteArrayDataReaderFactory.CreateReader(caBlob), ctor, new GenericParamContext());

		/// <summary>
		/// Reads a custom attribute
		/// </summary>
		/// <param name="module">Owner module</param>
		/// <param name="reader">A reader positioned at the the first byte of the CA blob</param>
		/// <param name="ctor">Custom attribute constructor</param>
		/// <returns>A new <see cref="CustomAttribute"/> instance</returns>
		public static CustomAttribute Read(ModuleDef module, DataReader reader, ICustomAttributeType? ctor) =>
			Read(module, ref reader, ctor, new GenericParamContext());

		/// <summary>
		/// Reads a custom attribute
		/// </summary>
		/// <param name="module">Owner module</param>
		/// <param name="caBlob">CA blob</param>
		/// <param name="ctor">Custom attribute constructor</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="CustomAttribute"/> instance</returns>
		public static CustomAttribute Read(ModuleDef module, byte[] caBlob, ICustomAttributeType? ctor, GenericParamContext gpContext) =>
			Read(module, ByteArrayDataReaderFactory.CreateReader(caBlob), ctor, gpContext);

		/// <summary>
		/// Reads a custom attribute
		/// </summary>
		/// <param name="module">Owner module</param>
		/// <param name="reader">A stream positioned at the the first byte of the CA blob</param>
		/// <param name="ctor">Custom attribute constructor</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="CustomAttribute"/> instance</returns>
		public static CustomAttribute Read(ModuleDef module, DataReader reader, ICustomAttributeType? ctor, GenericParamContext gpContext) =>
			Read(module, ref reader, ctor, gpContext);

		/// <summary>
		/// Reads a custom attribute
		/// </summary>
		/// <param name="module">Owner module</param>
		/// <param name="reader">A stream positioned at the the first byte of the CA blob</param>
		/// <param name="ctor">Custom attribute constructor</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="CustomAttribute"/> instance</returns>
		static CustomAttribute Read(ModuleDef module, ref DataReader reader, ICustomAttributeType? ctor, GenericParamContext gpContext) {
			var caReader = new CustomAttributeReader(module, ref reader, gpContext);
			CustomAttribute ca;
			try {
				if (ctor is null)
					ca = caReader.CreateRaw(ctor);
				else
					ca = caReader.Read(ctor);
			}
			catch (Exception ex) when (ex is CABlobParserException or IOException) {
				ca = caReader.CreateRaw(ctor);
			}
			return ca;
		}

		/// <summary>
		/// Reads custom attribute named arguments
		/// </summary>
		/// <param name="module">Owner module</param>
		/// <param name="reader">A reader positioned at the first named argument. It must end where the named arguments end.</param>
		/// <param name="numNamedArgs">Number of named arguments to read from <paramref name="reader"/></param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <param name="isOriginalData"><c>true</c> if <paramref name="reader"/> reads the module's metadata</param>
		/// <returns>A list of <see cref="CANamedArgument"/>s or <c>null</c> if some error
		/// occurred.</returns>
		internal static List<CANamedArgument>? ReadNamedArguments(ModuleDef module, ref DataReader reader, int numNamedArgs, GenericParamContext gpContext, bool isOriginalData = false) {
			try {
				var caReader = new CustomAttributeReader(module, ref reader, gpContext, isOriginalData);
				var namedArgs = caReader.ReadNamedArguments(numNamedArgs);
				// The underlying type of an enum was guessed: it's only right if the named arguments end where the
				// reader ends (the caller's reader ends at the end of the named arguments)
				if (caReader.verifyReadAllBytes && caReader.reader.Position != caReader.reader.Length)
					return null;
				reader.CurrentOffset = caReader.reader.CurrentOffset;
				return namedArgs;
			}
			catch (Exception ex) when (ex is CABlobParserException or IOException) {
				return null;
			}
		}

		CustomAttributeReader(ModuleDefMD readerModule, uint offset, GenericParamContext gpContext) {
			module = readerModule;
			caBlobOffset = offset;
			isOriginalData = true;
			reader = readerModule.BlobStream.CreateReader(offset);
			startPosition = 0;
			recursionCounter = new RecursionCounter();
			verifyReadAllBytes = false;
			this.gpContext = gpContext;
		}

		CustomAttributeReader(ModuleDef module, ref DataReader reader, GenericParamContext gpContext, bool isOriginalData = false) {
			this.module = module;
			this.isOriginalData = isOriginalData;
			caBlobOffset = 0;
			this.reader = reader;
			startPosition = reader.Position;
			recursionCounter = new RecursionCounter();
			verifyReadAllBytes = false;
			this.gpContext = gpContext;
		}

		// The caller's reader can have other data before the blob
		readonly byte[] GetRawBlob() {
			var blobReader = reader;
			blobReader.Position = startPosition;
			return blobReader.ReadRemainingBytes();
		}

		CustomAttribute Read(ICustomAttributeType? ctor, GenericAttributeConstructor? genericCtor = null) {
			var methodSig = ctor?.MethodSig;
			if (methodSig is null || methodSig.IsInvalid)
				throw new CABlobParserException("ctor is null or not a method");

			// Not null if it's a generic attribute, eg. [My<int>(1)]
			IList<TypeSig>? typeArgs = null;
			if (ctor is MemberRef mrCtor && mrCtor.Class is TypeSpec owner && owner.TypeSig.RemovePinnedAndModifiers() is GenericInstSig gis)
				typeArgs = gis.GenericArguments;

			var methodSigParams = methodSig.Params;
			bool isEmpty = methodSigParams.Count == 0 && reader.Position == reader.Length;
			if (!isEmpty && reader.ReadUInt16() != 1)
				throw new CABlobParserException("Invalid CA blob prolog");

			var ctorArgs = new List<CAArgument>(methodSigParams.Count);
			int count = methodSigParams.Count;
			for (int i = 0; i < count; i++) {
				// T can be anywhere in the parameter's type, eg. T[] or an enum nested in a generic type: Owner<T>.Kind
				var paramType = genericCtor is not null ? genericCtor.GetParameterType(i, methodSigParams[i], typeArgs) : GenericTypeArgsSubstitutor.Substitute(methodSigParams[i], typeArgs);
				ctorArgs.Add(ReadFixedArg(paramType.RemovePinnedAndModifiers()));
			}

			// Some tools don't write the next ushort if there are no named arguments. That's not accepted if the
			// underlying type of an enum was guessed: a 16-bit enum value followed by the ushort is also 4 bytes,
			// and would be read as an Int32 enum value without the ushort.
			if (verifyReadAllBytes && reader.Position == reader.Length)
				throw new CABlobParserException("The enum type is unknown and there's no named argument count");
			// .NET Framework and .NET 8 (CustomAttributeData) also ignore a single byte
			int numNamedArgs = reader.BytesLeft < 2 ? 0 : reader.ReadUInt16();
			List<CANamedArgument> namedArgs;
			if (numNamedArgs < 0x8000)
				namedArgs = ReadNamedArguments(numNamedArgs);
			else {
				// The CLR reads the number as a UInt16, but reflection reads it as an Int16, and a negative number is no
				// named arguments. Use reflection's way if the CLR's way can't be read.
				uint namedArgsPosition = reader.Position;
				bool oldVerifyReadAllBytes = verifyReadAllBytes;
				try {
					namedArgs = ReadNamedArguments(numNamedArgs);
				}
				catch (Exception ex) when (ex is CABlobParserException or IOException && !isInvalidEnumValue) {
					reader.Position = namedArgsPosition;
					verifyReadAllBytes = oldVerifyReadAllBytes;
					namedArgs = [];
				}
			}

			// verifyReadAllBytes will be set when we guess the underlying type of an enum.
			// To make sure we guessed right, verify that we read all bytes.
			if (verifyReadAllBytes && reader.Position != reader.Length)
				throw new CABlobParserException("Not all CA blob bytes were read");

			return new CustomAttribute(ctor, ctorArgs, namedArgs, caBlobOffset);
		}

		List<CANamedArgument> ReadNamedArguments(int numNamedArgs) {
			// The CLR and reflection don't read a blob with fewer named arguments than its count says
			if (unchecked((uint)numNamedArgs) >= 0x4000_0000 || (uint)numNamedArgs * 4 > reader.BytesLeft)
				throw new CABlobParserException("Invalid number of named arguments");
			var namedArgs = new List<CANamedArgument>(numNamedArgs);
			for (int i = 0; i < numNamedArgs; i++) {
				if (reader.Position == reader.Length)
					throw new CABlobParserException("Missing named arguments");
				namedArgs.Add(ReadNamedArgument());
			}
			return namedArgs;
		}

		CAArgument ReadFixedArg(TypeSig? argType) {
			if (!recursionCounter.Increment())
				throw new CABlobParserException("Too much recursion");
			if (argType is null)
				throw new CABlobParserException("null argType");
			CAArgument result;

			// Reflection reads a multi-dimensional array argument like a single-dimensional array of its element type
			if (argType is ArraySigBase arrayType)
				result = ReadArrayArgument(arrayType);
			else
				result = ReadElem(argType);

			recursionCounter.Decrement();
			return result;
		}

		CAArgument ReadElem(TypeSig? argType) {
			if (argType is null)
				throw new CABlobParserException("null argType");
			var value = ReadValue((SerializationType)argType.ElementType, argType, out var realArgType);
			if (realArgType is null)
				throw new CABlobParserException("Invalid arg type");

			// One example when this is true is when prop/field type is object and
			// value type is string[]
			if (value is CAArgument argument)
				return argument;

			return new CAArgument(realArgType, value);
		}

		object? ReadValue(SerializationType etype, TypeSig? argType, out TypeSig? realArgType) {
			if (!recursionCounter.Increment())
				throw new CABlobParserException("Too much recursion");

			object? result;
			switch (etype) {
			case SerializationType.Boolean:
				realArgType = module.CorLibTypes.Boolean;
				result = reader.ReadByte() != 0;
				break;

			case SerializationType.Char:
				realArgType = module.CorLibTypes.Char;
				result = reader.ReadChar();
				break;

			case SerializationType.I1:
				realArgType = module.CorLibTypes.SByte;
				result = reader.ReadSByte();
				break;

			case SerializationType.U1:
				realArgType = module.CorLibTypes.Byte;
				result = reader.ReadByte();
				break;

			case SerializationType.I2:
				realArgType = module.CorLibTypes.Int16;
				result = reader.ReadInt16();
				break;

			case SerializationType.U2:
				realArgType = module.CorLibTypes.UInt16;
				result = reader.ReadUInt16();
				break;

			case SerializationType.I4:
				realArgType = module.CorLibTypes.Int32;
				result = reader.ReadInt32();
				break;

			case SerializationType.U4:
				realArgType = module.CorLibTypes.UInt32;
				result = reader.ReadUInt32();
				break;

			case SerializationType.I8:
				realArgType = module.CorLibTypes.Int64;
				result = reader.ReadInt64();
				break;

			case SerializationType.U8:
				realArgType = module.CorLibTypes.UInt64;
				result = reader.ReadUInt64();
				break;

			case SerializationType.R4:
				realArgType = module.CorLibTypes.Single;
				result = reader.ReadSingle();
				break;

			case SerializationType.R8:
				realArgType = module.CorLibTypes.Double;
				result = reader.ReadDouble();
				break;

			case SerializationType.String:
				realArgType = module.CorLibTypes.String;
				result = ReadUTF8String();
				break;

			// It's ET.ValueType if it's eg. a ctor enum arg type
			case (SerializationType)ElementType.ValueType:
				if (argType is null)
					throw new CABlobParserException("Invalid element type");
				var valueTypeDef = GetTypeDef(argType);
				if (valueTypeDef is null ? IsSystemClass(argType) : IsClass(valueTypeDef) && !IsOriginalEnum(valueTypeDef)) {
					// The CLR doesn't check that it's a value type if the metadata version is 1.x. Make sure that all bytes are
					// read: it could also be an enum, but the resolver found another version of the assembly.
					verifyReadAllBytes = true;
					goto case (SerializationType)ElementType.Class;
				}
				realArgType = argType;
				result = ReadEnumValueOf(argType, valueTypeDef);
				break;

			// It's ET.Object if it's a ctor object arg type
			case (SerializationType)ElementType.Object:
			case SerializationType.TaggedObject:
				realArgType = ReadFieldOrPropType();
				var arraySig = realArgType as SZArraySig;
				if (arraySig is not null)
					result = ReadArrayArgument(arraySig);
				else if (realArgType.ElementType == ElementType.Object) {
					// A boxed value whose type is System.Object: the CLR reads the next boxed value (old CLRs create an
					// empty System.Object). The extra box is kept so the writer writes the same bytes again.
					var boxedValue = ReadValue(SerializationType.TaggedObject, realArgType, out var boxedType);
					if (boxedType is null)
						throw new CABlobParserException("Invalid arg type");
					result = new CAArgument(realArgType, boxedValue is CAArgument boxedArg ? boxedArg : new CAArgument(boxedType, boxedValue));
				}
				else
					result = ReadValue((SerializationType)realArgType.ElementType, realArgType, out _);
				break;

			// It's ET.Class if it's eg. a ctor System.Type arg type
			case (SerializationType)ElementType.Class:
				var tdr = argType as TypeDefOrRefSig;
				if (tdr is not null && tdr.Namespace == "System" && IsCorLibClass(tdr.TypeDefOrRef)) {
					if (tdr.TypeName == "Type") {
						result = ReadValue(SerializationType.Type, tdr, out realArgType);
						break;
					}
					if (tdr.TypeName == "String") {
						result = ReadValue(SerializationType.String, tdr, out realArgType);
						break;
					}
					if (tdr.TypeName == "Object") {
						result = ReadValue(SerializationType.TaggedObject, tdr, out realArgType);
						break;
					}
				}

				// The CLR reads an argument whose type is any other class or interface like a System.Object argument
				var classTypeDef = GetTypeDef(argType);
				if (classTypeDef is not null && IsClass(classTypeDef)) {
					result = ReadValue(SerializationType.TaggedObject, argType, out realArgType);
					break;
				}

				// An enum or a primitive type, the CLR doesn't check that it's a class if the metadata version is 1.x. Or
				// assume it's an enum if it couldn't be resolved.
				realArgType = argType;
				verifyReadAllBytes = true;
				result = ReadEnumValueOf(argType, classTypeDef);
				break;

			case (SerializationType)ElementType.GenericInst:
				if (argType is GenericInstSig) {
					var genericTypeDef = GetTypeDef(argType);
					// An enum nested in a generic type, or assume it's one if it couldn't be resolved
					if (genericTypeDef is null || genericTypeDef.IsEnum) {
						realArgType = argType;
						result = ReadEnumValueOf(argType, genericTypeDef);
						break;
					}
					// The CLR also reads an argument whose type is a generic instance of a class or interface like a
					// System.Object argument
					if (IsClass(genericTypeDef)) {
						result = ReadValue(SerializationType.TaggedObject, argType, out realArgType);
						break;
					}
				}
				throw new CABlobParserException("Invalid element type");

			// Reflection reads an argument whose type is a pointer, a function pointer or a by-ref type like a
			// System.Object argument (Type.IsClass is true for these types). The CLR can't create the attribute.
			case (SerializationType)ElementType.Ptr:
			case (SerializationType)ElementType.ByRef:
			case (SerializationType)ElementType.FnPtr:
			// The CLR loads a class for these types of its own signatures (a generic parameter, a native value type,
			// System.__Canon) and reads the argument like a System.Object argument, see the ET.Class case above
			case (SerializationType)ElementType.VarZapSig:
			case (SerializationType)ElementType.NativeValueTypeZapSig:
			case (SerializationType)ElementType.CanonZapSig:
				result = ReadValue(SerializationType.TaggedObject, argType, out realArgType);
				break;

			case SerializationType.Type:
				realArgType = argType;
				result = ReadType(true);
				break;

			case SerializationType.Enum:
				realArgType = ReadType(false);
				result = ReadEnumValueOf(realArgType, GetTypeDef(realArgType));
				break;

			default:
				throw new CABlobParserException("Invalid element type");
			}

			recursionCounter.Decrement();
			return result;
		}

		// The CLR compares the loaded type: the type ref's assembly can also be an assembly that forwards the type. If it
		// can't be resolved, it's System.Type, System.String or System.Object if it has that name.
		internal static bool IsCorLibClass(ITypeDefOrRef? type) =>
			type?.DefinitionAssembly.IsCorLib() == true || type.ResolveTypeDef() is not TypeDef td || td.DefinitionAssembly.IsCorLib();

		// true if it's a class that ReadValue() knows by its name
		static bool IsSystemClass(TypeSig type) =>
			type is TypeDefOrRefSig tdr && tdr.Namespace == "System" && tdr.TypeName is "Type" or "String" or "Object" && IsCorLibClass(tdr.TypeDefOrRef);

		// true if it's a class or an interface, false if it's a value type or could be one: if the base type is called
		// System.Enum but can't be resolved, TypeDef.IsEnum and IsValueType are false. The value of an enum must not be read
		// like a System.Object argument, its first byte would be the type of a boxed value.
		internal static bool IsClass(TypeDef type) =>
			!type.IsValueType &&
			(type.BaseType?.ScopeType is not { Namespace: "System", Name.String: "Enum" or "ValueType" } baseType || baseType.ResolveTypeDef() is not null);

		// typeDef: the type or null if it can't be resolved
		object? ReadEnumValueOf(TypeSig? type, TypeDef? typeDef) {
			var underlyingType = GetEnumUnderlyingType(typeDef);
			if (isOriginalData && typeDef is { IsEnum: true }) {
				// The value was written with the underlying type that the enum had then. If that's not its type anymore, the
				// value gets the new type, or the blob is kept if the value can't be converted.
				var origEnum = (object?)type == removedEnumReplacement ? removedEnum : typeDef as TypeDefMD;
				var origType = origEnum?.GetOriginalEnumElementType() ?? ElementType.End;
				// It's End if it's not known, eg. if it was another enum that can't be resolved. The enum was then changed if its
				// type is known now. If the new type isn't known, ReadEnumValue() assumes that it's Int32.
				if (origEnum is not null && origType == ElementType.End && underlyingType?.ElementType is >= ElementType.Boolean and <= ElementType.R8 ||
					origType != ElementType.End && origType != (underlyingType?.ElementType ?? ElementType.I4)) {
					hasOldEnumValue = true;
					if (origType != ElementType.End && underlyingType is not null) {
						// The byte of a Boolean can have any value
						var origValue = ReadValue(origType == ElementType.Boolean ? SerializationType.U1 : (SerializationType)origType, null, out _);
						if (ConvertEnumValue(origValue, underlyingType.ElementType) is { } newValue)
							return newValue;
					}
					isInvalidEnumValue = true;
					throw new CABlobParserException("The enum's type was changed and the value can't be converted");
				}
			}
			return ReadEnumValue(underlyingType);
		}

		// Returns null if the new type can't have exactly the same value. The CLR also allows enums with the types Boolean, Char,
		// R4 and R8. A Boolean is 0 or 1.
		internal static object? ConvertEnumValue(object? value, ElementType type) {
			// The value if it's an integer, and the value if a double can have it
			decimal? integer;
			double? real;
			switch (value) {
			case float or double:
				real = Convert.ToDouble(value, CultureInfo.InvariantCulture);
				integer = ToInteger(real.Value);
				break;
			case char c:
				return ConvertEnumValue((ushort)c, type);
			case sbyte or byte or short or ushort or int or uint or long or ulong:
				integer = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
				real = Convert.ToDouble(value, CultureInfo.InvariantCulture);
				if (ToInteger(real.Value) != integer)
					real = null;
				break;
			default:
				return null;
			}

			if (type == ElementType.R8)
				return real;
			if (type == ElementType.R4) {
				if (real is not double d)
					return null;
				float f = (float)d;
				return f == d || double.IsNaN(d) ? f : null;
			}
			if (integer is not decimal number)
				return null;
			return type switch {
				ElementType.Boolean when number is 0 or 1 => number == 1,
				ElementType.Char when number is >= char.MinValue and <= char.MaxValue => (char)(ushort)number,
				ElementType.I1 when number is >= sbyte.MinValue and <= sbyte.MaxValue => (sbyte)number,
				ElementType.U1 when number is >= byte.MinValue and <= byte.MaxValue => (byte)number,
				ElementType.I2 when number is >= short.MinValue and <= short.MaxValue => (short)number,
				ElementType.U2 when number is >= ushort.MinValue and <= ushort.MaxValue => (ushort)number,
				ElementType.I4 when number is >= int.MinValue and <= int.MaxValue => (int)number,
				ElementType.U4 when number is >= uint.MinValue and <= uint.MaxValue => (uint)number,
				ElementType.I8 when number is >= long.MinValue and <= long.MaxValue => (long)number,
				ElementType.U8 when number is >= ulong.MinValue and <= ulong.MaxValue => (ulong)number,
				_ => (object?)null,
			};
		}

		// Returns null if it isn't an integer that fits in 64 bits. The conversion from double to decimal isn't used: it rounds
		// the value to 15 digits.
		static decimal? ToInteger(double value) {
			const double minInt64 = -9223372036854775808.0, maxUInt64 = 18446744073709551616.0;
			if (!(value >= minInt64 && value < maxUInt64) || Math.Floor(value) != value)
				return null;
			return value < 0 ? (long)value : (ulong)value;
		}

		object? ReadEnumValue(TypeSig? underlyingType) {
			if (underlyingType is not null) {
				// C# doesn't allow a floating point type but the CLR does, and it also reads the values
				if (underlyingType.ElementType is < ElementType.Boolean or > ElementType.R8)
					throw new CABlobParserException("Invalid enum underlying type");
				return ReadValue((SerializationType)underlyingType.ElementType, underlyingType, out _);
			}

			// We couldn't resolve the type ref. It should be an enum, but we don't know for sure.
			// Most enums use Int32 as the underlying type. Assume that's true also in this case.
			// Since we're guessing, verify that we've read all CA blob bytes. If we haven't, then
			// we probably guessed wrong.
			verifyReadAllBytes = true;
			return reader.ReadInt32();
		}

		TypeSig? ReadType(bool canReturnNull) {
			var name = ReadUTF8String();
			if (canReturnNull && name is null)
				return null;
			var asmRefFinder = new CAAssemblyRefFinder(module, isOriginalData);
			var type = TypeNameParser.ParseClrTypeNameAsTypeSig(module, UTF8String.ToSystemStringOrEmpty(name), asmRefFinder, gpContext)
				?? throw new CABlobParserException("Could not parse type");
			if (asmRefFinder.RemovedType is TypeDefMD removedType) {
				removedEnum = removedType;
				removedEnumReplacement = type;
			}
			return type;
		}

		/// <summary>
		/// Gets the enum's underlying type
		/// </summary>
		/// <param name="td">An enum type or <c>null</c> if we couldn't resolve the type ref</param>
		/// <returns>The underlying type or <c>null</c> if <paramref name="td"/> is <c>null</c></returns>
		/// <exception cref="CABlobParserException">If <paramref name="td"/> is not an enum</exception>
		static TypeSig? GetEnumUnderlyingType(TypeDef? td) {
			if (td is null)
				return null;
			if (!td.IsEnum) {
				// The CLR reads a primitive type written as a value type (ELEMENT_TYPE_VALUETYPE System.Int32)
				return GetPrimitiveType(td) ?? throw new CABlobParserException("Not an enum");
			}
			return td.GetEnumUnderlyingType();
		}

		// true if it was an enum when the module was loaded
		readonly bool IsOriginalEnum(TypeDef type) =>
			isOriginalData && type is TypeDefMD typeMD && typeMD.GetOriginalEnumElementType() != ElementType.End;

		internal static CorLibTypeSig? GetPrimitiveType(TypeDef type) =>
			type.Module?.CorLibTypes.GetCorLibTypeSig(type) is CorLibTypeSig sig && IsPrimitiveType(sig) ? sig : null;

		static bool IsPrimitiveType(TypeSig type) => type is CorLibTypeSig { ElementType: >= ElementType.Boolean and <= ElementType.R8 };

		/// <summary>
		/// Converts <paramref name="type"/> to a <see cref="TypeDef"/>, possibly resolving
		/// a <see cref="TypeRef"/>. If it's a generic instance type, its generic type is used.
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>A <see cref="TypeDef"/> or <c>null</c> if we couldn't resolve the
		/// <see cref="TypeRef"/> or if <paramref name="type"/> is some other type spec</returns>
		static TypeDef? GetTypeDef(TypeSig? type) {
			if (type is GenericInstSig gis)
				type = gis.GenericType;
			if (type is TypeDefOrRefSig tdr) {
				var td = tdr.TypeDef;
				if (td is not null)
					return td;

				var tr = tdr.TypeRef;
				if (tr is not null)
					return tr.Resolve();
			}

			return null;
		}

		CAArgument ReadArrayArgument(ArraySigBase arrayType) {
			if (!recursionCounter.Increment())
				throw new CABlobParserException("Too much recursion");
			var arg = new CAArgument(arrayType);

			int arrayCount = reader.ReadInt32();
			var readElementType = arrayType.Next.RemovePinnedAndModifiers();
			if (arrayCount == -1) { // -1 if it's null
			}
			else if (arrayCount < 0 || (uint)arrayCount > reader.BytesLeft / (uint)GetMinimumElementSize(readElementType))
				throw new CABlobParserException("Array is too big");
			else {
				// Elements that can't contain arrays are read right after this, so the list can have the right
				// size. Other elements can be arrays that claim the same bytes again, so all lists together
				// could be many times bigger than the blob before an element fails to be read. Those lists
				// grow as elements are read, and each element uses at least one byte.
				var array = new List<CAArgument>(IsFixedSizeElement(readElementType) ? arrayCount : Math.Min(arrayCount, MaxInitialArrayCapacity));
				arg.Value = array;
				for (int i = 0; i < arrayCount; i++)
					array.Add(ReadFixedArg(readElementType));
			}

			recursionCounter.Decrement();
			return arg;
		}

		const int MaxInitialArrayCapacity = 1024;

		// The number of bytes an element of this type uses at least. Each value uses at least one byte (a null
		// string, a type tag, an array count, ...), and the size of a primitive value is known.
		static int GetMinimumElementSize(TypeSig? elementType) =>
			elementType?.ElementType switch {
				ElementType.Char or ElementType.I2 or ElementType.U2 => 2,
				ElementType.I4 or ElementType.U4 or ElementType.R4 => 4,
				ElementType.I8 or ElementType.U8 or ElementType.R8 => 8,
				_ => 1,
			};

		// true if an element of this type has a fixed size and can't contain an array
		static bool IsFixedSizeElement(TypeSig? elementType) {
			var etype = elementType?.ElementType;
			return etype is >= ElementType.Boolean and <= ElementType.R8;
		}

		CANamedArgument ReadNamedArgument() {
			var isField = (SerializationType)reader.ReadByte() switch {
				SerializationType.Property => false,
				SerializationType.Field => true,
				_ => throw new CABlobParserException("Named argument is not a field/property"),
			};
			var fieldPropType = ReadFieldOrPropType();
			var name = ReadUTF8String();
			var argument = ReadFixedArg(fieldPropType);

			return new CANamedArgument(isField, fieldPropType, name, argument);
		}

		TypeSig ReadFieldOrPropType() {
			if (!recursionCounter.Increment())
				throw new CABlobParserException("Too much recursion");
			var result = (SerializationType)reader.ReadByte() switch {
				SerializationType.Boolean => module.CorLibTypes.Boolean,
				SerializationType.Char => module.CorLibTypes.Char,
				SerializationType.I1 => module.CorLibTypes.SByte,
				SerializationType.U1 => module.CorLibTypes.Byte,
				SerializationType.I2 => module.CorLibTypes.Int16,
				SerializationType.U2 => module.CorLibTypes.UInt16,
				SerializationType.I4 => module.CorLibTypes.Int32,
				SerializationType.U4 => module.CorLibTypes.UInt32,
				SerializationType.I8 => module.CorLibTypes.Int64,
				SerializationType.U8 => module.CorLibTypes.UInt64,
				SerializationType.R4 => module.CorLibTypes.Single,
				SerializationType.R8 => module.CorLibTypes.Double,
				SerializationType.String => module.CorLibTypes.String,
				SerializationType.SZArray => new SZArraySig(ReadArrayElementType()),
				SerializationType.Type => new ClassSig(module.CorLibTypes.GetTypeRef("System", "Type")),
				SerializationType.TaggedObject => module.CorLibTypes.Object,
				SerializationType.Enum => ReadEnumType(),
				_ => throw new CABlobParserException("Invalid type"),
			};
			recursionCounter.Decrement();
			return result;
		}

		TypeSig ReadArrayElementType() {
			// The CLR also reads System.Type[] if it's written with ELEMENT_TYPE_CLASS. Reflection doesn't.
			if (reader.CanRead(1U)) {
				if (reader.ReadByte() == (byte)ElementType.Class)
					return new ClassSig(module.CorLibTypes.GetTypeRef("System", "Type"));
				reader.Position--;
			}
			return ReadFieldOrPropType();
		}

		TypeSig ReadEnumType() {
			// The CLR and reflection don't read an enum value whose type is a class or another struct that isn't an enum. An
			// enum that can't be resolved is read with a guessed underlying type.
			// ReadType() only returns null if the arg is true
			var type = ReadType(false)!;

			// The name can also be the name of an array, a pointer or a by-ref type (Ns.Enum[], Ns.Enum*, Ns.Enum&), or of
			// a type that is known even if it can't be resolved (System.Int32, System.String, System.Void, ...)
			// The CLR reads a value of a primitive type (the name is eg. System.Byte). Reflection doesn't.
			if (IsPrimitiveType(type))
				return type;
			if (type is not (ClassOrValueTypeSig or GenericInstSig))
				throw new CABlobParserException("Not an enum");
			if (GetTypeDef(type) is TypeDef td ? !td.IsEnum : IsSystemType(type))
				throw new CABlobParserException("Not an enum");
			return type;
		}

		// System.Type has its own type code, see ReadValue()
		static bool IsSystemType(TypeSig type) =>
			type is TypeDefOrRefSig tdr && tdr.DefinitionAssembly.IsCorLib() && tdr.Namespace == "System" && tdr.TypeName == "Type";

		UTF8String? ReadUTF8String() {
			if (reader.ReadByte() == 0xFF)
				return null;
			reader.Position--;
			if (!reader.TryReadCompressedUInt32(out uint len))
				throw new CABlobParserException("Could not read compressed UInt32");
			if (len == 0)
				return UTF8String.Empty;
			return new UTF8String(reader.ReadBytes((int)len));
		}
	}
}
