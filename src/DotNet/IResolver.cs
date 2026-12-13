// dnlib: See LICENSE.txt for more info

using System;
using System.ComponentModel;

namespace dnlib.DotNet {
	/// <summary>
	/// Resolves types, methods, fields
	/// </summary>
	public interface IResolver : ITypeResolver, IMemberRefResolver {
		/// <summary>
		/// <c>true</c> to project WinMD types to CLR types, eg. <c>Windows.UI.Xaml.Interop.TypeName</c>
		/// gets converted to <c>System.Type</c> before trying to resolve the type. This is enabled
		/// by default in <see cref="Resolver"/>.
		/// </summary>
		bool ProjectWinMDRefs { get; set; }

		/// <summary>
		/// <c>true</c> if a <see cref="TypeRef"/> can be resolved to a module's global type (<c>&lt;Module&gt;</c>) or a type
		/// nested in it. It's also used by <see cref="ExportedType.Resolve()"/> if this is the module's resolver
		/// (<see cref="ModuleContext.Resolver"/>). The default is <c>false</c> in <see cref="Resolver"/>, like the CLR, which
		/// usually doesn't find them. The CLR finds them in two cases, and dnlib then needs this option:
		/// <list type="bullet">
		/// <item>A ReadyToRun image in .NET (eg. <c>System.Private.CoreLib</c>): a <see cref="TypeRef"/> whose scope is an
		/// <see cref="AssemblyRef"/>, the module itself or <c>null</c> resolves to the global type, and a type nested in
		/// such a <see cref="TypeRef"/> to a type nested in the global type.</item>
		/// <item>.NET Framework, if the manifest has an <see cref="ExportedType"/> row of the global type of another module
		/// of the assembly: a <see cref="TypeRef"/> to the assembly resolves to that module's global type.</item>
		/// </list>
		/// dnlib doesn't know whether a module is a ReadyToRun image, and if it's <c>true</c>, it also resolves a
		/// <see cref="TypeRef"/> whose scope is a <see cref="ModuleRef"/>, which the CLR never does. Use a
		/// <see cref="SigComparer"/> with <see cref="SigComparerOptions.TypeRefCanReferenceGlobalType"/> to compare
		/// such a <see cref="TypeRef"/> with the type that it resolves to.
		/// </summary>
		bool TypeRefCanReferenceGlobalType { get; set; }
	}

	/// <summary>
	/// Resolves types
	/// </summary>
	public interface ITypeResolver {
		/// <summary>
		/// Resolves a type
		/// </summary>
		/// <param name="typeRef">The type</param>
		/// <param name="sourceModule">The module that needs to resolve the type or <c>null</c></param>
		/// <returns>A <see cref="TypeDef"/> instance or <c>null</c> if it couldn't be resolved</returns>
		TypeDef? Resolve(TypeRef? typeRef, ModuleDef? sourceModule);
	}

	/// <summary>
	/// Resolves fields and methods
	/// </summary>
	public interface IMemberRefResolver {
		/// <summary>
		/// Resolves a method or a field
		/// </summary>
		/// <param name="memberRef">A method/field reference</param>
		/// <returns>A <see cref="MethodDef"/> or a <see cref="FieldDef"/> instance or <c>null</c>
		/// if it couldn't be resolved.</returns>
		IMemberForwarded? Resolve(MemberRef? memberRef);
	}

	public static partial class Extensions {
		/// <summary>
		/// Resolves a type
		/// </summary>
		/// <param name="self">this</param>
		/// <param name="typeRef">The type</param>
		/// <returns>A <see cref="TypeDef"/> instance or <c>null</c> if it couldn't be resolved</returns>
		public static TypeDef? Resolve(this ITypeResolver self, TypeRef? typeRef) => self.Resolve(typeRef, null);

		/// <summary>
		/// Resolves a type
		/// </summary>
		/// <param name="self">this</param>
		/// <param name="typeRef">The type</param>
		/// <returns>A <see cref="TypeDef"/> instance</returns>
		/// <exception cref="TypeResolveException">If the type couldn't be resolved</exception>
		public static TypeDef ResolveOrThrow(this ITypeResolver self, TypeRef? typeRef) => self.ResolveOrThrow(typeRef, null);

		/// <summary>
		/// Resolves a type
		/// </summary>
		/// <param name="self">this</param>
		/// <param name="typeRef">The type</param>
		/// <returns>A <see cref="TypeDef"/> instance</returns>
		/// <exception cref="TypeResolveException">If the type couldn't be resolved</exception>
		[Obsolete("Use " + nameof(ResolveOrThrow) + "() instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public static TypeDef ResolveThrow(this ITypeResolver self, TypeRef? typeRef) => ResolveOrThrow(self, typeRef);

		/// <summary>
		/// Resolves a type
		/// </summary>
		/// <param name="self">this</param>
		/// <param name="typeRef">The type</param>
		/// <param name="sourceModule">The module that needs to resolve the type or <c>null</c></param>
		/// <returns>A <see cref="TypeDef"/> instance</returns>
		/// <exception cref="TypeResolveException">If the type couldn't be resolved</exception>
		public static TypeDef ResolveOrThrow(this ITypeResolver self, TypeRef? typeRef, ModuleDef? sourceModule) {
			var type = self.Resolve(typeRef, sourceModule);
			if (type is not null)
				return type;
			throw new TypeResolveException($"Could not resolve type: {typeRef} ({typeRef?.DefinitionAssembly})");
		}

		/// <summary>
		/// Resolves a type
		/// </summary>
		/// <param name="self">this</param>
		/// <param name="typeRef">The type</param>
		/// <param name="sourceModule">The module that needs to resolve the type or <c>null</c></param>
		/// <returns>A <see cref="TypeDef"/> instance</returns>
		/// <exception cref="TypeResolveException">If the type couldn't be resolved</exception>
		[Obsolete("Use " + nameof(ResolveOrThrow) + "() instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public static TypeDef ResolveThrow(this ITypeResolver self, TypeRef? typeRef, ModuleDef? sourceModule) => ResolveOrThrow(self, typeRef, sourceModule);

		/// <summary>
		/// Resolves a method or a field
		/// </summary>
		/// <param name="self">this</param>
		/// <param name="memberRef">A method/field reference</param>
		/// <returns>A <see cref="MethodDef"/> or a <see cref="FieldDef"/> instance</returns>
		/// <exception cref="MemberRefResolveException">If the method/field couldn't be resolved</exception>
		public static IMemberForwarded ResolveOrThrow(this IMemberRefResolver self, MemberRef? memberRef) {
			var memberDef = self.Resolve(memberRef);
			if (memberDef is not null)
				return memberDef;
			throw new MemberRefResolveException($"Could not resolve method/field: {memberRef} ({memberRef?.GetDefinitionAssembly()})");
		}

		/// <summary>
		/// Resolves a method or a field
		/// </summary>
		/// <param name="self">this</param>
		/// <param name="memberRef">A method/field reference</param>
		/// <returns>A <see cref="MethodDef"/> or a <see cref="FieldDef"/> instance</returns>
		/// <exception cref="MemberRefResolveException">If the method/field couldn't be resolved</exception>
		[Obsolete("Use " + nameof(ResolveOrThrow) + "() instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public static IMemberForwarded ResolveThrow(this IMemberRefResolver self, MemberRef? memberRef) => ResolveOrThrow(self, memberRef);

		/// <summary>
		/// Resolves a field
		/// </summary>
		/// <param name="self">this</param>
		/// <param name="memberRef">A field reference</param>
		/// <returns>A <see cref="FieldDef"/> instance or <c>null</c> if it couldn't be resolved.</returns>
		public static FieldDef? ResolveField(this IMemberRefResolver self, MemberRef? memberRef) => self.Resolve(memberRef) as FieldDef;

		/// <summary>
		/// Resolves a field
		/// </summary>
		/// <param name="self">this</param>
		/// <param name="memberRef">A field reference</param>
		/// <returns>A <see cref="FieldDef"/> instance or <c>null</c> if it couldn't be resolved.</returns>
		/// <exception cref="MemberRefResolveException">If the field couldn't be resolved</exception>
		public static FieldDef ResolveFieldOrThrow(this IMemberRefResolver self, MemberRef? memberRef) {
			if (self.Resolve(memberRef) is FieldDef field)
				return field;
			throw new MemberRefResolveException($"Could not resolve field: {memberRef} ({memberRef?.GetDefinitionAssembly()})");
		}

		/// <summary>
		/// Resolves a field
		/// </summary>
		/// <param name="self">this</param>
		/// <param name="memberRef">A field reference</param>
		/// <returns>A <see cref="FieldDef"/> instance or <c>null</c> if it couldn't be resolved.</returns>
		/// <exception cref="MemberRefResolveException">If the field couldn't be resolved</exception>
		[Obsolete("Use " + nameof(ResolveFieldOrThrow) + "() instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public static FieldDef ResolveFieldThrow(this IMemberRefResolver self, MemberRef? memberRef) => ResolveFieldOrThrow(self, memberRef);

		/// <summary>
		/// Resolves a method
		/// </summary>
		/// <param name="self">this</param>
		/// <param name="memberRef">A method reference</param>
		/// <returns>A <see cref="MethodDef"/> instance or <c>null</c> if it couldn't be resolved.</returns>
		public static MethodDef? ResolveMethod(this IMemberRefResolver self, MemberRef? memberRef) => self.Resolve(memberRef) as MethodDef;

		/// <summary>
		/// Resolves a method
		/// </summary>
		/// <param name="self">this</param>
		/// <param name="memberRef">A method reference</param>
		/// <returns>A <see cref="MethodDef"/> instance or <c>null</c> if it couldn't be resolved.</returns>
		/// <exception cref="MemberRefResolveException">If the method couldn't be resolved</exception>
		public static MethodDef ResolveMethodOrThrow(this IMemberRefResolver self, MemberRef? memberRef) {
			if (self.Resolve(memberRef) is MethodDef method)
				return method;
			throw new MemberRefResolveException($"Could not resolve method: {memberRef} ({memberRef?.GetDefinitionAssembly()})");
		}

		/// <summary>
		/// Resolves a method
		/// </summary>
		/// <param name="self">this</param>
		/// <param name="memberRef">A method reference</param>
		/// <returns>A <see cref="MethodDef"/> instance or <c>null</c> if it couldn't be resolved.</returns>
		/// <exception cref="MemberRefResolveException">If the method couldn't be resolved</exception>
		[Obsolete("Use " + nameof(ResolveMethodOrThrow) + "() instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public static MethodDef ResolveMethodThrow(this IMemberRefResolver self, MemberRef? memberRef) => ResolveMethodOrThrow(self, memberRef);
	}
}
