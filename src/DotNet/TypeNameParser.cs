// dnlib: See LICENSE.txt for more info

using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Text;

namespace dnlib.DotNet {
	/// <summary>
	/// Thrown by <see cref="TypeNameParser"/> when it fails to parse a type name
	/// </summary>
	public class TypeNameParserException : Exception {
		/// <summary>
		/// Default constructor
		/// </summary>
		public TypeNameParserException() {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="message">Exception message</param>
		public TypeNameParserException(string message)
			: base(message) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="message">Exception message</param>
		/// <param name="innerException">Inner exception or <c>null</c> if none</param>
		public TypeNameParserException(string message, Exception? innerException)
			: base(message, innerException) {
		}
	}

	/// <summary>
	/// Helps <see cref="TypeNameParser"/> create types
	/// </summary>
	public interface IAssemblyRefFinder {
		/// <summary>
		/// Finds a <see cref="TypeRef"/>'s <see cref="AssemblyRef"/> when the original assembly
		/// info is missing from the full type name.
		/// </summary>
		/// <param name="nonNestedTypeRef">A non-nested <see cref="TypeRef"/></param>
		/// <returns><paramref name="nonNestedTypeRef"/>'s <see cref="AssemblyRef"/> or <c>null</c></returns>
		AssemblyRef? FindAssemblyRef(TypeRef nonNestedTypeRef);
	}

	/// <summary>
	/// Parses a type name and creates an <see cref="IType"/>
	/// </summary>
	/// <remarks>
	/// White space after the <c>+</c> of a nested type is part of the nested type's name, like in .NET 9 and later:
	/// <c>Ns.Outer+ Inner</c> is the nested type <c>" Inner"</c>. .NET Framework and .NET 8 and earlier skip that
	/// white space (it's the nested type <c>Inner</c>).
	/// </remarks>
	public abstract class TypeNameParser : IDisposable {
		/// <summary>Owner module</summary>
		protected ModuleDef ownerModule;
		readonly GenericParamContext gpContext;
		readonly string text;
		int textPosition;
		private protected readonly IAssemblyRefFinder? typeNameParserHelper;
		// Not null if the type name was read from this module's metadata, see CAAssemblyRefFinder.OriginalModule
		internal ModuleDefMD? OriginalModule => (typeNameParserHelper as CAAssemblyRefFinder)?.OriginalModule;
		RecursionCounter recursionCounter;
		// dnlib's own syntax: a type name that starts with '!' is a generic param ("!0", "!!0"), see
		// FullNameFactory. It's false for type names that the CLR parses (see ParseClrTypeName()).
		internal bool allowGenericSigs = true;

		/// <summary>
		/// Parses a Reflection type name and creates a <see cref="ITypeDefOrRef"/>
		/// </summary>
		/// <param name="ownerModule">Module that will own the returned <see cref="ITypeDefOrRef"/></param>
		/// <param name="typeFullName">Full name of type</param>
		/// <param name="typeNameParserHelper">Helper class</param>
		/// <returns>A new <see cref="ITypeDefOrRef"/> instance</returns>
		/// <exception cref="TypeNameParserException">If parsing failed</exception>
		public static ITypeDefOrRef ParseReflectionOrThrow(ModuleDef ownerModule, string typeFullName, IAssemblyRefFinder? typeNameParserHelper) =>
			ParseReflectionOrThrow(ownerModule, typeFullName, typeNameParserHelper, new GenericParamContext());

		/// <summary>
		/// Parses a Reflection type name and creates a <see cref="ITypeDefOrRef"/>
		/// </summary>
		/// <param name="ownerModule">Module that will own the returned <see cref="ITypeDefOrRef"/></param>
		/// <param name="typeFullName">Full name of type</param>
		/// <param name="typeNameParserHelper">Helper class</param>
		/// <returns>A new <see cref="ITypeDefOrRef"/> instance</returns>
		/// <exception cref="TypeNameParserException">If parsing failed</exception>
		[Obsolete("Use " + nameof(ParseReflectionOrThrow) + "() instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public static ITypeDefOrRef ParseReflectionThrow(ModuleDef ownerModule, string typeFullName, IAssemblyRefFinder? typeNameParserHelper) => ParseReflectionOrThrow(ownerModule, typeFullName, typeNameParserHelper);

		/// <summary>
		/// Parses a Reflection type name and creates a <see cref="ITypeDefOrRef"/>
		/// </summary>
		/// <param name="ownerModule">Module that will own the returned <see cref="ITypeDefOrRef"/></param>
		/// <param name="typeFullName">Full name of type</param>
		/// <param name="typeNameParserHelper">Helper class</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="ITypeDefOrRef"/> instance</returns>
		/// <exception cref="TypeNameParserException">If parsing failed</exception>
		public static ITypeDefOrRef ParseReflectionOrThrow(ModuleDef ownerModule, string typeFullName, IAssemblyRefFinder? typeNameParserHelper, GenericParamContext gpContext) {
			using var parser = new ReflectionTypeNameParser(ownerModule, RemoveNullTerminator(typeFullName), typeNameParserHelper, gpContext);
			return parser.Parse();
		}

		/// <summary>
		/// Parses a Reflection type name and creates a <see cref="ITypeDefOrRef"/>
		/// </summary>
		/// <param name="ownerModule">Module that will own the returned <see cref="ITypeDefOrRef"/></param>
		/// <param name="typeFullName">Full name of type</param>
		/// <param name="typeNameParserHelper">Helper class</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="ITypeDefOrRef"/> instance</returns>
		/// <exception cref="TypeNameParserException">If parsing failed</exception>
		[Obsolete("Use " + nameof(ParseReflectionOrThrow) + "() instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public static ITypeDefOrRef ParseReflectionThrow(ModuleDef ownerModule, string typeFullName, IAssemblyRefFinder? typeNameParserHelper, GenericParamContext gpContext) => ParseReflectionOrThrow(ownerModule, typeFullName, typeNameParserHelper, gpContext);

		/// <summary>
		/// Parses a Reflection type name and creates a <see cref="ITypeDefOrRef"/>
		/// </summary>
		/// <param name="ownerModule">Module that will own the returned <see cref="ITypeDefOrRef"/></param>
		/// <param name="typeFullName">Full name of type</param>
		/// <param name="typeNameParserHelper">Helper class</param>
		/// <returns>A new <see cref="ITypeDefOrRef"/> instance or <c>null</c> if parsing failed</returns>
		public static ITypeDefOrRef? ParseReflection(ModuleDef ownerModule, string typeFullName, IAssemblyRefFinder? typeNameParserHelper) =>
			ParseReflection(ownerModule, typeFullName, typeNameParserHelper, new GenericParamContext());

		/// <summary>
		/// Parses a Reflection type name and creates a <see cref="ITypeDefOrRef"/>
		/// </summary>
		/// <param name="ownerModule">Module that will own the returned <see cref="ITypeDefOrRef"/></param>
		/// <param name="typeFullName">Full name of type</param>
		/// <param name="typeNameParserHelper">Helper class</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="ITypeDefOrRef"/> instance or <c>null</c> if parsing failed</returns>
		public static ITypeDefOrRef? ParseReflection(ModuleDef ownerModule, string typeFullName, IAssemblyRefFinder? typeNameParserHelper, GenericParamContext gpContext) {
			try {
				return ParseReflectionOrThrow(ownerModule, typeFullName, typeNameParserHelper, gpContext);
			}
			catch (TypeNameParserException) {
				return null;
			}
		}

		/// <summary>
		/// Parses a Reflection type name and creates a <see cref="TypeSig"/>
		/// </summary>
		/// <param name="ownerModule">Module that will own the returned <see cref="TypeSig"/></param>
		/// <param name="typeFullName">Full name of type</param>
		/// <param name="typeNameParserHelper">Helper class</param>
		/// <returns>A new <see cref="TypeSig"/> instance</returns>
		/// <exception cref="TypeNameParserException">If parsing failed</exception>
		public static TypeSig ParseAsTypeSigReflectionOrThrow(ModuleDef ownerModule, string typeFullName, IAssemblyRefFinder? typeNameParserHelper) =>
			ParseAsTypeSigReflectionOrThrow(ownerModule, typeFullName, typeNameParserHelper, new GenericParamContext());

		/// <summary>
		/// Parses a Reflection type name and creates a <see cref="TypeSig"/>
		/// </summary>
		/// <param name="ownerModule">Module that will own the returned <see cref="TypeSig"/></param>
		/// <param name="typeFullName">Full name of type</param>
		/// <param name="typeNameParserHelper">Helper class</param>
		/// <returns>A new <see cref="TypeSig"/> instance</returns>
		/// <exception cref="TypeNameParserException">If parsing failed</exception>
		[Obsolete("Use " + nameof(ParseAsTypeSigReflectionOrThrow) + "() instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public static TypeSig ParseAsTypeSigReflectionThrow(ModuleDef ownerModule, string typeFullName, IAssemblyRefFinder? typeNameParserHelper) => ParseAsTypeSigReflectionOrThrow(ownerModule, typeFullName, typeNameParserHelper);

		/// <summary>
		/// Parses a Reflection type name and creates a <see cref="TypeSig"/>
		/// </summary>
		/// <param name="ownerModule">Module that will own the returned <see cref="TypeSig"/></param>
		/// <param name="typeFullName">Full name of type</param>
		/// <param name="typeNameParserHelper">Helper class</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="TypeSig"/> instance</returns>
		/// <exception cref="TypeNameParserException">If parsing failed</exception>
		public static TypeSig ParseAsTypeSigReflectionOrThrow(ModuleDef ownerModule, string typeFullName, IAssemblyRefFinder? typeNameParserHelper, GenericParamContext gpContext) {
			using var parser = new ReflectionTypeNameParser(ownerModule, RemoveNullTerminator(typeFullName), typeNameParserHelper, gpContext);
			return parser.ParseAsTypeSig();
		}

		/// <summary>
		/// Parses a Reflection type name and creates a <see cref="TypeSig"/>
		/// </summary>
		/// <param name="ownerModule">Module that will own the returned <see cref="TypeSig"/></param>
		/// <param name="typeFullName">Full name of type</param>
		/// <param name="typeNameParserHelper">Helper class</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="TypeSig"/> instance</returns>
		/// <exception cref="TypeNameParserException">If parsing failed</exception>
		[Obsolete("Use " + nameof(ParseAsTypeSigReflectionOrThrow) + "() instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public static TypeSig ParseAsTypeSigReflectionThrow(ModuleDef ownerModule, string typeFullName, IAssemblyRefFinder? typeNameParserHelper, GenericParamContext gpContext) => ParseAsTypeSigReflectionOrThrow(ownerModule, typeFullName, typeNameParserHelper, gpContext);

		/// <summary>
		/// Parses a Reflection type name and creates a <see cref="TypeSig"/>
		/// </summary>
		/// <param name="ownerModule">Module that will own the returned <see cref="TypeSig"/></param>
		/// <param name="typeFullName">Full name of type</param>
		/// <param name="typeNameParserHelper">Helper class</param>
		/// <returns>A new <see cref="TypeSig"/> instance or <c>null</c> if parsing failed</returns>
		public static TypeSig? ParseAsTypeSigReflection(ModuleDef ownerModule, string typeFullName, IAssemblyRefFinder? typeNameParserHelper) =>
			ParseAsTypeSigReflection(ownerModule, typeFullName, typeNameParserHelper, new GenericParamContext());

		/// <summary>
		/// Parses a Reflection type name and creates a <see cref="TypeSig"/>
		/// </summary>
		/// <param name="ownerModule">Module that will own the returned <see cref="TypeSig"/></param>
		/// <param name="typeFullName">Full name of type</param>
		/// <param name="typeNameParserHelper">Helper class</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="TypeSig"/> instance or <c>null</c> if parsing failed</returns>
		public static TypeSig? ParseAsTypeSigReflection(ModuleDef ownerModule, string typeFullName, IAssemblyRefFinder? typeNameParserHelper, GenericParamContext gpContext) {
			try {
				return ParseAsTypeSigReflectionOrThrow(ownerModule, typeFullName, typeNameParserHelper, gpContext);
			}
			catch (TypeNameParserException) {
				return null;
			}
		}

		/// <summary>
		/// Parses a type name that the CLR parses too: a type name in a custom attribute, marshal or DeclSecurity blob
		/// or in a .resources file. Like the CLR, a name that starts with '!' is a type name, not dnlib's generic param
		/// syntax ("!0", "!!0"): a generic param can't be in such a name.
		/// </summary>
		internal static TypeSig ParseClrTypeNameAsTypeSigOrThrow(ModuleDef ownerModule, string typeFullName, IAssemblyRefFinder? typeNameParserHelper, GenericParamContext gpContext) {
			using var parser = new ReflectionTypeNameParser(ownerModule, RemoveNullTerminator(typeFullName), typeNameParserHelper, gpContext) { allowGenericSigs = false };
			return parser.ParseAsTypeSig();
		}

		/// <summary>
		/// <see cref="ParseClrTypeNameAsTypeSigOrThrow"/> but returns <c>null</c> if parsing failed
		/// </summary>
		internal static TypeSig? ParseClrTypeNameAsTypeSig(ModuleDef ownerModule, string typeFullName, IAssemblyRefFinder? typeNameParserHelper, GenericParamContext gpContext) {
			try {
				return ParseClrTypeNameAsTypeSigOrThrow(ownerModule, typeFullName, typeNameParserHelper, gpContext);
			}
			catch (TypeNameParserException) {
				return null;
			}
		}

		/// <summary>
		/// <see cref="ParseClrTypeNameAsTypeSigOrThrow"/> but returns an <see cref="ITypeDefOrRef"/> or <c>null</c> if
		/// parsing failed
		/// </summary>
		internal static ITypeDefOrRef? ParseClrTypeName(ModuleDef ownerModule, string typeFullName, IAssemblyRefFinder? typeNameParserHelper, GenericParamContext gpContext) {
			try {
				using var parser = new ReflectionTypeNameParser(ownerModule, RemoveNullTerminator(typeFullName), typeNameParserHelper, gpContext) { allowGenericSigs = false };
				return parser.Parse();
			}
			catch (TypeNameParserException) {
				return null;
			}
		}

		/// <summary>
		/// A type name ends at the first null char: the CLR's type name parser gets a null-terminated string, so eg.
		/// <c>Ns.Type\0xyz</c> in a custom attribute blob (or passed to <c>Type.GetType()</c>) is <c>Ns.Type</c>.
		/// </summary>
		static string RemoveNullTerminator(string typeFullName) {
			if (typeFullName is null)
				return typeFullName!;
			int index = typeFullName.IndexOf('\0');
			return index < 0 ? typeFullName : typeFullName.Substring(0, index);
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="ownerModule">Module that will own the returned <see cref="IType"/></param>
		/// <param name="typeFullName">Full name of type</param>
		/// <param name="typeNameParserHelper">Helper class</param>
		protected TypeNameParser(ModuleDef ownerModule, string typeFullName, IAssemblyRefFinder? typeNameParserHelper)
			: this(ownerModule, typeFullName, typeNameParserHelper, new GenericParamContext()) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="ownerModule">Module that will own the returned <see cref="IType"/></param>
		/// <param name="typeFullName">Full name of type</param>
		/// <param name="typeNameParserHelper">Helper class</param>
		/// <param name="gpContext">Generic parameter context</param>
		protected TypeNameParser(ModuleDef ownerModule, string typeFullName, IAssemblyRefFinder? typeNameParserHelper, GenericParamContext gpContext) {
			this.ownerModule = ownerModule;
			text = typeFullName ?? string.Empty;
			this.typeNameParserHelper = typeNameParserHelper;
			this.gpContext = gpContext;
		}

		/// <summary>
		/// Parses a type name and creates a <see cref="IType"/>
		/// </summary>
		/// <returns>A new <see cref="IType"/> instance</returns>
		/// <exception cref="TypeNameParserException">If parsing failed</exception>
		internal ITypeDefOrRef Parse() => ownerModule.UpdateRowId(ParseAsTypeSig().ToTypeDefOrRef());

		/// <summary>
		/// Parses a type name and creates a <see cref="TypeSig"/>
		/// </summary>
		/// <returns>A new <see cref="TypeSig"/> instance</returns>
		/// <exception cref="TypeNameParserException">If parsing failed</exception>
		internal abstract TypeSig ParseAsTypeSig();

		/// <summary>
		/// Increment recursion counter
		/// </summary>
		/// <exception cref="TypeNameParserException">If this method has been called too many times</exception>
		protected void RecursionIncrement() {
			if (!recursionCounter.Increment())
				throw new TypeNameParserException("Stack overflow");
		}

		/// <summary>
		/// Decrement recursion counter
		/// </summary>
		protected void RecursionDecrement() => recursionCounter.Decrement();

		/// <inheritdoc/>
		public void Dispose() {
			Dispose(true);
			GC.SuppressFinalize(this);
		}

		/// <summary>
		/// Dispose method
		/// </summary>
		/// <param name="disposing"><c>true</c> if called by <see cref="Dispose()"/></param>
		protected virtual void Dispose(bool disposing) {
		}

		internal abstract class TSpec {
			public readonly ElementType etype;

			protected TSpec(ElementType etype) => this.etype = etype;
		}

		internal sealed class SZArraySpec : TSpec {
			public static readonly SZArraySpec Instance = new();
			SZArraySpec()
				: base(ElementType.SZArray) {
			}
		}

		internal sealed class ArraySpec : TSpec {
			public uint rank;
			public readonly IList<uint> sizes = [];
			public readonly IList<int> lowerBounds = [];

			public ArraySpec()
				: base(ElementType.Array) {
			}
		}

		internal sealed class GenericInstSpec : TSpec {
			public readonly List<TypeSig> args = [];

			public GenericInstSpec()
				: base(ElementType.GenericInst) {
			}
		}

		internal sealed class ByRefSpec : TSpec {
			public static readonly ByRefSpec Instance = new();
			ByRefSpec()
				: base(ElementType.ByRef) {
			}
		}

		internal sealed class PtrSpec : TSpec {
			public static readonly PtrSpec Instance = new();
			PtrSpec()
				: base(ElementType.Ptr) {
			}
		}

		internal GenericSig ReadGenericSig() {
			Verify(ReadChar() == '!', "Expected '!'");
			if (PeekChar() == '!') {
				ReadChar();
				return new GenericMVar(ReadUInt32(), gpContext.Method);
			}
			return new GenericVar(ReadUInt32(), gpContext.Type);
		}

		internal static TypeSig CreateTypeSig(IList<TSpec> tspecs, TypeSig currentSig) {
			int count = tspecs.Count;
			for (int i = 0; i < count; i++) {
				var tspec = tspecs[i];
				switch (tspec.etype) {
				case ElementType.SZArray:
					currentSig = new SZArraySig(currentSig);
					break;

				case ElementType.Array:
					var arraySpec = (ArraySpec)tspec;
					currentSig = new ArraySig(currentSig, arraySpec.rank, arraySpec.sizes, arraySpec.lowerBounds);
					break;

				case ElementType.GenericInst:
					var ginstSpec = (GenericInstSpec)tspec;
					// Eg. "List`1&[[System.Int32]]": the generic type would be null
					// A corlib type (eg. "System.Object[[System.Int32]], mscorlib") is a CorLibTypeSig, which a
					// GenericInstSig can't have: use its type
					if (currentSig is CorLibTypeSig corLibSig && corLibSig.TypeDefOrRef is ITypeDefOrRef corLibType)
						currentSig = corLibSig.IsValueType ? new ValueTypeSig(corLibType) : new ClassSig(corLibType);
					var genericType = currentSig as ClassOrValueTypeSig;
					Verify(genericType is not null, "Generic arguments must follow a generic type");
					currentSig = new GenericInstSig(genericType, ginstSpec.args);
					break;

				case ElementType.ByRef:
					currentSig = new ByRefSig(currentSig);
					break;

				case ElementType.Ptr:
					currentSig = new PtrSig(currentSig);
					break;

				default:
					Verify(false, "Unknown TSpec");
					break;
				}
			}
			return currentSig;
		}

		/// <summary>
		/// Reads a <see cref="TypeRef"/> including any possible nested <see cref="TypeRef"/>s.
		/// </summary>
		/// <param name="nestedChar">Character separating nested types</param>
		/// <returns>A new <see cref="TypeRef"/> instance, which could be nested.</returns>
		protected TypeRef ReadTypeRefAndNestedNoAssembly(char nestedChar) => ReadTypeRefAndNestedNoAssembly(nestedChar, out _, out _);

		/// <param name="nestedChar">Nested char</param>
		/// <param name="nonNestedTypeRef">The non-nested TypeRef, the first one that is read</param>
		/// <param name="nonNestedNetFrameworkName">The namespace and name that .NET Framework searches, see
		/// <see cref="GetNamespaceAndName"/>, or <c>null</c> if it's the name of <paramref name="nonNestedTypeRef"/></param>
		private protected TypeRef ReadTypeRefAndNestedNoAssembly(char nestedChar, out TypeRef nonNestedTypeRef, out KeyValuePair<string, string>? nonNestedNetFrameworkName) {
			var typeRef = ReadTypeRefNoAssembly(isNested: false, out nonNestedNetFrameworkName);
			nonNestedTypeRef = typeRef;
			while (true) {
				SkipWhite();
				if (PeekChar() != nestedChar)
					break;
				ReadChar();
				// White space after the '+' is part of the nested type's name, like in .NET 9 and later. .NET Framework
				// and .NET 8 and earlier skip it ("Ns.Outer+ Inner" is the nested type "Inner", here it's " Inner").
				var newTypeRef = ReadTypeRefNoAssembly(isNested: true, out _);
				newTypeRef.ResolutionScope = typeRef;
				typeRef = newTypeRef;
			}
			return typeRef;
		}

		/// <summary>
		/// Reads a namespace and name and creates a TypeRef. Does not read any nested types.
		/// </summary>
		/// <returns>A new <see cref="TypeRef"/> instance</returns>
		protected TypeRef ReadTypeRefNoAssembly() => ReadTypeRefNoAssembly(isNested: false, out _);

		TypeRefUser ReadTypeRefNoAssembly(bool isNested, out KeyValuePair<string, string>? netFrameworkName) {
			// White space after the '+' is part of the nested type's name
			bool skipWhite = !isNested;
			// White space is important here. Any white space before the comma/EOF must be
			// parsed as part of the name.
			GetNamespaceAndName(ReadId(false, false, skipWhite), isNested, out var ns, out var name, out netFrameworkName);
			return ownerModule.UpdateRowId(new TypeRefUser(ownerModule, ns, name));
		}

		// Like ns::FindSep() (utilcode/namespaceutil.cpp): if there are two dots, the name starts with the second one,
		// eg. "A..B" is the type ".B" in the namespace "A"
		// netFrameworkName: the namespace and name that .NET Framework searches, or null if it's the same type. ".B" is the type
		// "B" in .NET and ".B" in .NET Framework. ".A.B" is the type "B" in the namespace ".A" in .NET, .NET Framework ignores
		// the first dot.
		static void GetNamespaceAndName(string fullName, bool isNested, out string ns, out string name, out KeyValuePair<string, string>? netFrameworkName) {
			int index = fullName.LastIndexOf('.');
			bool isDoubleDot = index > 0 && fullName[index - 1] == '.';
			if (isDoubleDot)
				index--;
			// A nested type's name can start with a dot. The CLR doesn't find a type that isn't nested by such a name.
			// "..B" is always the type ".B".
			netFrameworkName = index == 0 && !isNested && !isDoubleDot && fullName.Length > 1 ? new KeyValuePair<string, string>(string.Empty, fullName) : null;
			if (index < 0 || (index == 0 && isNested && !isDoubleDot)) {
				ns = string.Empty;
				name = fullName;
			}
			else {
				ns = fullName.Substring(0, index);
				name = fullName.Substring(index + 1);
				if (index > 1 && !isNested && fullName[0] == '.' && fullName[1] != '.')
					netFrameworkName = new KeyValuePair<string, string>(ns.Substring(1), name);
			}
		}

		internal static TypeSig? ToTypeSig(ITypeDefOrRef type) {
			if (type is TypeDef td)
				return ToTypeSig(td, td.IsValueType);
			if (type is TypeRef tr)
				return ToTypeSig(tr, IsValueType(tr));
			if (type is TypeSpec ts)
				return ts.TypeSig;
			Verify(false, "Unknown type");
			return null;
		}

		static TypeSig ToTypeSig(ITypeDefOrRef type, bool isValueType) => isValueType ? (TypeSig)new ValueTypeSig(type) : new ClassSig(type);

		internal AssemblyRef FindAssemblyRef(TypeRef? nonNestedTypeRef) {
			AssemblyRef? asmRef = null;
			if (nonNestedTypeRef is not null && typeNameParserHelper is not null)
				asmRef = typeNameParserHelper.FindAssemblyRef(nonNestedTypeRef);
			if (asmRef is not null)
				return asmRef;
			var ownerAsm = ownerModule.Assembly;
			// Only the flags of a reference are copied (ToAssemblyRef() copies all of them), like CAAssemblyRefFinder
			if (ownerAsm is not null)
				return ownerModule.UpdateRowId(new AssemblyRefUser(ownerAsm));
			return AssemblyRef.CurrentAssembly;
		}

		internal static bool IsValueType(TypeRef typeRef) => typeRef is not null && typeRef.IsValueType;

		internal static void Verify(bool b, string msg) {
			if (!b)
				throw new TypeNameParserException(msg);
		}

		internal void SkipWhite() {
			while (true) {
				int next = PeekChar();
				if (next == -1)
					break;
				if (!char.IsWhiteSpace(unchecked((char)next)))
					break;
				ReadChar();
			}
		}

		// Not char.IsDigit(): it's any Unicode digit, and only 0-9 are digits of an array bound
		internal static bool IsDigit(int c) => c is >= '0' and <= '9';

		internal uint ReadUInt32() {
			SkipWhite();
			bool readInt = false;
			uint val = 0;
			while (true) {
				int c = PeekChar();
				if (!IsDigit(c))
					break;
				ReadChar();
				uint digit = (uint)(c - '0');
				Verify(val <= (uint.MaxValue - digit) / 10, "Integer overflow");
				val = val * 10 + digit;
				readInt = true;
			}
			Verify(readInt, "Expected an integer");
			return val;
		}

		internal int ReadInt32() {
			SkipWhite();

			bool isSigned = false;
			if (PeekChar() == '-') {
				isSigned = true;
				ReadChar();
			}

			uint val = ReadUInt32();
			if (isSigned) {
				Verify(val <= (uint)int.MaxValue + 1, "Integer overflow");
				return unchecked(-(int)val);
			}
			else {
				Verify(val <= (uint)int.MaxValue, "Integer overflow");
				return (int)val;
			}
		}

		string ReadId(bool ignoreWhiteSpace, bool ignoreEqualSign, bool skipWhite) {
			if (skipWhite)
				SkipWhite();
			var sb = new StringBuilder();
			int c;
			while ((c = GetIdChar(ignoreWhiteSpace, ignoreEqualSign)) != -1)
				sb.Append((char)c);
			Verify(sb.Length > 0, "Expected an id");
			return sb.ToString();
		}

		/// <summary>
		/// Peeks the next char. -1 if no more chars.
		/// </summary>
		protected int PeekChar() => textPosition < text.Length ? text[textPosition] : -1;

		/// <summary>
		/// Gets the next char or -1 if no more chars
		/// </summary>
		protected int ReadChar() => textPosition < text.Length ? text[textPosition++] : -1;

		/// <summary>
		/// Checks whether the next chars are a bound of an array dimension ("0..4", "-1..." or "0 .. 4"), nothing is read. A type
		/// can also have a name that starts with a digit or '-': "G`1[0]" is a generic type and its argument is the type "0".
		/// </summary>
		internal bool IsArrayBound() {
			int i = textPosition;
			if (i < text.Length && text[i] == '-')
				i++;
			int digitsStart = i;
			while (i < text.Length && IsDigit(text[i]))
				i++;
			if (i == digitsStart)
				return false;
			while (i < text.Length && char.IsWhiteSpace(text[i]))
				i++;
			if (i + 2 >= text.Length || text[i] != '.' || text[i + 1] != '.')
				return false;
			i += 2;
			if (text[i] == '.')
				return true;
			while (i < text.Length && char.IsWhiteSpace(text[i]))
				i++;
			return i < text.Length && (text[i] == '-' || IsDigit(text[i]));
		}

		/// <summary>
		/// Gets the next ID char or <c>-1</c> if no more ID chars
		/// </summary>
		/// <param name="ignoreWhiteSpace"><c>true</c> if white space should be ignored</param>
		/// <param name="ignoreEqualSign"><c>true</c> if equal sign '=' should be ignored</param>
		internal abstract int GetIdChar(bool ignoreWhiteSpace, bool ignoreEqualSign);
	}

	/// <summary>
	/// Parses reflection type names. Grammar http://msdn.microsoft.com/en-us/library/yfsftwz6.aspx
	/// </summary>
	sealed class ReflectionTypeNameParser : TypeNameParser {
		// > 0 if we're reading a bracketed generic argument, eg. "[System.Int32, mscorlib]"
		int bracketedTypeDepth;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="ownerModule">Module that will own the returned <see cref="IType"/></param>
		/// <param name="typeFullName">Full name of type</param>
		/// <param name="typeNameParserHelper">Helper class</param>
		/// <param name="gpContext">Generic parameter context</param>
		public ReflectionTypeNameParser(ModuleDef ownerModule, string typeFullName, IAssemblyRefFinder? typeNameParserHelper, GenericParamContext gpContext)
			: base(ownerModule, typeFullName, typeNameParserHelper, gpContext) {
		}

		/// <summary>
		/// Parses an assembly name
		/// </summary>
		/// <param name="asmFullName">Full assembly name</param>
		/// <returns>A new <see cref="AssemblyRef"/> instance or <c>null</c> if parsing failed</returns>
		public static AssemblyRef? ParseAssemblyRef(string asmFullName) => ParseAssemblyRef(asmFullName, new GenericParamContext());

		/// <summary>
		/// Parses an assembly name
		/// </summary>
		/// <param name="asmFullName">Full assembly name</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="AssemblyRef"/> instance or <c>null</c> if parsing failed</returns>
		public static AssemblyRef? ParseAssemblyRef(string asmFullName, GenericParamContext gpContext) {
			try {
				using var parser = new ReflectionTypeNameParser(null!, asmFullName, null, gpContext);
				return parser.ReadAssemblyRef();
			}
			catch {
				return null;
			}
		}

		/// <inheritdoc/>
		internal override TypeSig ParseAsTypeSig() {
			try {
				var type = ReadType(true);
				SkipWhite();
				Verify(PeekChar() == -1, "Extra input after type name");
				return type;
			}
			catch (TypeNameParserException) {
				throw;
			}
			catch (Exception ex) {
				throw new TypeNameParserException("Could not parse type name", ex);
			}
		}

		TypeSig ReadType(bool readAssemblyReference) {
			RecursionIncrement();
			TypeSig? result;

			SkipWhite();
			if (allowGenericSigs && PeekChar() == '!') {
				var currentSig = ReadGenericSig();
				var tspecs = ReadTSpecs();
				ReadOptionalAssemblyRef();
				result = CreateTypeSig(tspecs, currentSig);
			}
			else {
				// Don't use TypeRef.GetNonNestedTypeRef(), it stops after 1000 TypeRefs, like the CLR
				var typeRef = ReadTypeRefAndNestedNoAssembly('+', out var nonNestedTypeRef, out var netFrameworkName);
				var tspecs = ReadTSpecs();
				var asmRefInName = readAssemblyReference ? ReadOptionalAssemblyRef() : null;
				if (asmRefInName is not null && OriginalModule?.OriginalAssembly is AssemblyDef origAsm && ownerModule.Assembly is AssemblyDef currentAsm) {
					// The name was written when the assembly had its original name. It's still this assembly if the assembly
					// was renamed (or got a new version, key, etc), and another assembly if this one got that name.
					bool isThisAssembly = IsNameOf(asmRefInName, origAsm);
					if (isThisAssembly && !IsNameOf(asmRefInName, currentAsm))
						asmRefInName = ownerModule.UpdateRowId(new AssemblyRefUser(currentAsm));
					isOtherAssembly = !isThisAssembly;
				}
				else
					isOtherAssembly = false;
				var asmRef = asmRefInName ?? FindAssemblyRef(nonNestedTypeRef);
				nonNestedTypeRef.ResolutionScope = asmRef;
				// ".X" is the type "X" if it exists, like in .NET 8 and later, else the type ".X" if that one exists, like in
				// .NET Framework (files that were obfuscated for it have such names). The same for ".A.B".
				if (netFrameworkName is { } netFrameworkName2 && !Exists(asmRef, typeRef)) {
					var ns = nonNestedTypeRef.Namespace;
					var name = nonNestedTypeRef.Name;
					nonNestedTypeRef.Namespace = netFrameworkName2.Key;
					nonNestedTypeRef.Name = netFrameworkName2.Value;
					var asmRef2 = asmRefInName ?? FindAssemblyRef(nonNestedTypeRef);
					nonNestedTypeRef.ResolutionScope = asmRef2;
					if (Exists(asmRef2, typeRef))
						asmRef = asmRef2;
					else {
						nonNestedTypeRef.Namespace = ns;
						nonNestedTypeRef.Name = name;
						nonNestedTypeRef.ResolutionScope = asmRef;
					}
				}

				// Make sure the CorLib types are used whenever possible
				result = null;
				if (typeRef == nonNestedTypeRef) {
					var corLibSig = ownerModule.CorLibTypes.GetCorLibTypeSig(typeRef.Namespace, typeRef.Name, typeRef.DefinitionAssembly);
					if (corLibSig is not null)
						result = corLibSig;
				}
				if (result is null) {
					var typeDef = Resolve(asmRef, typeRef);
					if (typeDef is null && asmRefInName is null && typeRef != nonNestedTypeRef && IsThisAssembly(asmRef) &&
						(typeNameParserHelper as CAAssemblyRefFinder)?.FindNestedCorLibType(nonNestedTypeRef, typeRef) is AssemblyRef corLibAsmRef)
						nonNestedTypeRef.ResolutionScope = corLibAsmRef;
					result = ToTypeSig(typeDef is not null ? (ITypeDefOrRef)typeDef : typeRef);
				}

				if (tspecs.Count != 0)
					result = CreateTypeSig(tspecs, result!);
			}

			RecursionDecrement();
			return result!;
		}

		// A name without a public key (token) is a partial name ("Lib" or "Lib, Version=1.2.3.4"): like the CLR, it's
		// also the name of this assembly if this assembly has a strong name (the version must still be this
		// assembly's). "Lib, PublicKeyToken=null" (and nothing else) is such a name too in .NET Framework, but not
		// "Lib, Version=1.2.3.4, PublicKeyToken=null" or "Lib, Culture=neutral, PublicKeyToken=null".
		bool IsPartialNameOf(AssemblyRef asmRef, AssemblyDef asm) {
			if (asmRef != lastAssemblyRef)
				return false;
			if (lastHasPublicKeyOrToken && !(lastHasNullPublicKeyToken && !lastHasVersionOrCulture))
				return false;
			var token = PublicKeyBase.ToPublicKeyToken(asm.PublicKey);
			if (PublicKeyBase.IsNullOrEmpty2(token))
				return false;
			return AssemblyResolver.IsExactMatch(new AssemblyNameInfo(asmRef) { PublicKeyOrToken = token }, asm, null);
		}

		// true if the assembly name of the type isn't the name this assembly had when the module was loaded
		bool isOtherAssembly;

		// The type can be in this module or in another assembly
		bool Exists(AssemblyRef asmRef, TypeRef typeRef) {
			if (ownerModule.Assembly is null && asmRef == AssemblyRef.CurrentAssembly)
				return ownerModule.Find(typeRef) is not null;
			return Resolve(asmRef, typeRef) is not null || ownerModule.Context.Resolver.Resolve(typeRef, ownerModule) is not null;
		}

		// A name without a version (or with a version number that has no value) is this assembly too.
		// The full name of an assembly whose version has such a number is written without it.
		bool IsNameOf(AssemblyRef asmRef, AssemblyDef asm) =>
			(AssemblyResolver.IsExactMatch(asmRef, asm, null) || IsPartialNameOf(asmRef, asm)) && asmRef.IsRetargetable == asm.IsRetargetable;

		bool IsThisAssembly(AssemblyRef asmRef) =>
			ownerModule.Assembly is AssemblyDef asm ? IsNameOf(asmRef, asm) : asmRef == AssemblyRef.CurrentAssembly;

		TypeDef? Resolve(AssemblyRef asmRef, TypeRef typeRef) {
			// Type arguments are resolved before the generic type, and it could be a removed type
			var finder = typeNameParserHelper as CAAssemblyRefFinder;
			if (finder is not null)
				finder.RemovedType = null;
			var asm = ownerModule.Assembly;
			if (asm is null) {
				// A netmodule
				if (asmRef != AssemblyRef.CurrentAssembly || OriginalModule?.FindOriginalTypeDef(typeRef) is not TypeDef type)
					return null;
				if (type.Module is not null)
					return type.Module == ownerModule ? type : null;
				// It was removed: there could be a new type with the name
				if (finder is not null)
					finder.RemovedType = type;
				return ownerModule.Find(typeRef);
			}
			if (isOtherAssembly || !IsNameOf(asmRef, asm))
				return null;
			if (finder?.OriginalModule is ModuleDefMD originalModule) {
				var origType = originalModule.FindOriginalTypeDef(typeRef);
				if (origType?.Module is not null)
					return origType;
				// It was removed: there could be a new type with the name
				finder.RemovedType = origType;
			}
			// Finding a type is slow if the module's type cache isn't enabled (all types are checked),
			// and this method is called once per type, so try to find it without checking all types.
			// Not if code added top-level types: the normal search returns the last type with the name,
			// which could be one of them, and the fast search only knows the original types.
			if (ownerModule is ModuleDefMD readerModule && !readerModule.EnableTypeDefFindCache && readerModule.HasOriginalTopLevelTypeCount) {
				var fastTd = readerModule.FindTypeDefFast(typeRef, asm);
				if (fastTd is not null && fastTd.Module == ownerModule)
					return fastTd;
			}
			var td = asm.Find(typeRef);
			return td is not null && td.Module == ownerModule ? td : null;
		}

		AssemblyRefUser? ReadOptionalAssemblyRef() {
			SkipWhite();
			if (PeekChar() == ',') {
				ReadChar();
				return ReadAssemblyRef();
			}
			return null;
		}

		List<TSpec> ReadTSpecs() {
			var tspecs = new List<TSpec>();
			while (true) {
				SkipWhite();
				switch (PeekChar()) {
				case '[':   // SZArray, Array, or GenericInst
					ReadChar();
					SkipWhite();
					var peeked = PeekChar();
					if (peeked == ']') {
						// SZ array
						Verify(ReadChar() == ']', "Expected ']'");
						tspecs.Add(SZArraySpec.Instance);
					}
					else if (peeked == '*' || peeked == ',' || IsArrayBound()) {
						// Array

						var arraySpec = new ArraySpec();
						arraySpec.rank = 0;
						while (true) {
							SkipWhite();
							int c = PeekChar();
							if (c == '*')
								ReadChar();
							else if (c is ',' or ']') {
							}
							else if (c == '-' || IsDigit(c)) {
								int lower = ReadInt32();
								uint? size;
								SkipWhite();
								Verify(ReadChar() == '.', "Expected '.'");
								Verify(ReadChar() == '.', "Expected '.'");
								if (PeekChar() == '.') {
									ReadChar();
									size = null;
								}
								else {
									SkipWhite();
									if (PeekChar() == '-') {
										int upper = ReadInt32();
										Verify(upper >= lower, "upper < lower");
										size = unchecked((uint)(upper - lower + 1));
										Verify(size.Value is not 0 and <= 0x1FFFFFFF, "Invalid size");
									}
									else {
										uint upper = ReadUInt32();
										long lsize = (long)upper - (long)lower + 1;
										Verify(lsize is > 0 and <= 0x1FFFFFFF, "Invalid size");
										size = (uint)lsize;
									}
								}
								if ((uint)arraySpec.lowerBounds.Count == arraySpec.rank)
									arraySpec.lowerBounds.Add(lower);
								if (size.HasValue && (uint)arraySpec.sizes.Count == arraySpec.rank)
									arraySpec.sizes.Add(size.Value);
							}
							else
								Verify(false, "Unknown char");

							arraySpec.rank++;
							SkipWhite();
							if (PeekChar() != ',')
								break;
							ReadChar();
						}

						Verify(ReadChar() == ']', "Expected ']'");
						tspecs.Add(arraySpec);
					}
					else {
						// Generic args

						var ginstSpec = new GenericInstSpec();
						while (true) {
							SkipWhite();
							peeked = PeekChar();
							bool needSeperators = peeked == '[';
							if (peeked == ']')
								break;
							Verify(!needSeperators || ReadChar() == '[', "Expected '['");
							if (needSeperators)
								bracketedTypeDepth++;
							ginstSpec.args.Add(ReadType(needSeperators));
							if (needSeperators)
								bracketedTypeDepth--;
							SkipWhite();
							Verify(!needSeperators || ReadChar() == ']', "Expected ']'");
							SkipWhite();
							if (PeekChar() != ',')
								break;
							ReadChar();
						}

						Verify(ReadChar() == ']', "Expected ']'");
						tspecs.Add(ginstSpec);
					}
					break;

				case '&':   // ByRef
					ReadChar();
					tspecs.Add(ByRefSpec.Instance);
					break;

				case '*':   // Ptr
					ReadChar();
					tspecs.Add(PtrSpec.Instance);
					break;

				default:
					return tspecs;
				}
			}
		}

		// The last assembly name that was read, and what it has
		AssemblyRef? lastAssemblyRef;
		bool lastHasPublicKeyOrToken;
		bool lastHasNullPublicKeyToken;
		bool lastHasVersionOrCulture;

		AssemblyRefUser ReadAssemblyRef() {
			var asmRef = new AssemblyRefUser();
			lastAssemblyRef = asmRef;
			lastHasPublicKeyOrToken = false;
			lastHasNullPublicKeyToken = false;
			lastHasVersionOrCulture = false;
			// A name without "Version=" has no version: it's a reference to any version, like in the CLR
			asmRef.Version = Utils.NoAssemblyVersion;
			ownerModule?.UpdateRowId(asmRef);

			asmRef.Name = ReadAssemblyNameId();
			SkipWhite();
			if (PeekChar() != ',')
				return asmRef;
			ReadChar();

			while (true) {
				SkipWhite();
				int c = PeekChar();
				if (c == -1 || (c == ']' && bracketedTypeDepth > 0))
					break;
				if (c == ']') {
					// Invalid, ignore it
					ReadChar();
					continue;
				}
				if (c == ',') {
					ReadChar();
					continue;
				}

				// "key=value". Anything else is ignored, eg. a key with a char that can't be in a type name ('*', '+',
				// ...): the CLR ignores unknown keys too.
				if (!ReadAssemblyAttribute(out var key, out var value, out bool isQuoted))
					continue;
				// Culture="" is the neutral culture, PublicKeyToken="" is no public key token and Unknown="" is ignored, but
				// a value without quotes can't be empty
				Verify(value.Length > 0 || isQuoted, "Expected a value");

				switch (key.ToUpperInvariant()) {
				case "VERSION":
					// The setters throw if the value is null; ParseAsTypeSig() and ParseAssemblyRef() catch it
					// AssemblyNameInfo and the public methods parse a version like System.Reflection.AssemblyName
					asmRef.Version = (Utils.ParseVersion(value) ?? (allowGenericSigs ? null : ParseNetFrameworkVersion(value)))!;
					lastHasVersionOrCulture = true;
					break;

				case "CONTENTTYPE":
					if (value.Equals("WindowsRuntime", StringComparison.OrdinalIgnoreCase))
						asmRef.ContentType = AssemblyAttributes.ContentType_WindowsRuntime;
					else
						asmRef.ContentType = AssemblyAttributes.ContentType_Default;
					break;

				case "RETARGETABLE":
					if (value.Equals("Yes", StringComparison.OrdinalIgnoreCase))
						asmRef.IsRetargetable = true;
					else
						asmRef.IsRetargetable = false;
					break;

				case "PUBLICKEY":
					if (value.Length == 0 || value.Equals("null", StringComparison.OrdinalIgnoreCase) ||
						value.Equals("neutral", StringComparison.OrdinalIgnoreCase))
						asmRef.PublicKeyOrToken = new PublicKey();
					else
						asmRef.PublicKeyOrToken = PublicKeyBase.CreatePublicKey(Utils.ParseBytes(value))!;
					asmRef.Attributes |= AssemblyAttributes.PublicKey;
					lastHasPublicKeyOrToken = true;
					lastHasNullPublicKeyToken = false;
					break;

				case "PUBLICKEYTOKEN":
					if (value.Length == 0 || value.Equals("null", StringComparison.OrdinalIgnoreCase) ||
						value.Equals("neutral", StringComparison.OrdinalIgnoreCase)) {
						asmRef.PublicKeyOrToken = new PublicKeyToken();
						lastHasNullPublicKeyToken = !lastHasPublicKeyOrToken;
					}
					else {
						asmRef.PublicKeyOrToken = PublicKeyBase.CreatePublicKeyToken(Utils.ParseBytes(value))!;
						lastHasNullPublicKeyToken = false;
					}
					asmRef.Attributes &= ~AssemblyAttributes.PublicKey;
					lastHasPublicKeyOrToken = true;
					break;

				case "CULTURE":
				case "LANGUAGE":
					lastHasVersionOrCulture = true;
					if (value.Equals("neutral", StringComparison.OrdinalIgnoreCase))
						asmRef.Culture = UTF8String.Empty;
					else
						asmRef.Culture = value;
					break;
				}
			}

			return asmRef;
		}

		// .NET Framework also reads a version that only has a major version, or whose major or minor version is 65535 (it's
		// not specified). .NET doesn't. Returns null if it's invalid.
		static Version? ParseNetFrameworkVersion(string value) {
			var parts = value.Split('.');
			if (parts.Length > 4)
				return null;
			var numbers = new ushort[] { ushort.MaxValue, ushort.MaxValue, ushort.MaxValue, ushort.MaxValue };
			for (int i = 0; i < parts.Length; i++) {
				if (!ushort.TryParse(parts[i], System.Globalization.NumberStyles.None, System.Globalization.NumberFormatInfo.InvariantInfo, out numbers[i]))
					return null;
			}
			return new Version(numbers[0], numbers[1], numbers[2], numbers[3]);
		}

		// An attribute ends at ',' (or at ']' in a bracketed generic argument), not at eg. white space or '+'.
		// Its key and value can be in quotes, like the name of the assembly. Returns false if it has no '='.
		// White space in an assembly name is only these chars, like in System.Reflection.AssemblyName. Any other
		// white space char (eg. a form feed) is a part of the name or value.
		static readonly char[] asmNameWhiteSpace = [' ', '\t', '\r', '\n'];

		void SkipAsmNameWhite() {
			while (true) {
				int next = PeekChar();
				if (next is not ' ' and not '\t' and not '\r' and not '\n')
					break;
				ReadChar();
			}
		}

		bool ReadAssemblyAttribute(out string key, out string value, out bool isQuoted) {
			isQuoted = false;
			var sb = new StringBuilder();
			int c;
			bool hasEqualSign = false;
			SkipAsmNameWhite();
			string? quotedKey = null;
			if (PeekChar() is '"' or '\'') {
				ReadQuotedAsmNameText(sb);
				quotedKey = sb.ToString();
			}
			while ((c = GetAsmNameChar(out bool isEscaped)) != -1) {
				if (c == '=' && !isEscaped) {
					hasEqualSign = true;
					break;
				}
				sb.Append((char)c);
			}
			key = quotedKey ?? sb.ToString().Trim(asmNameWhiteSpace);
			value = string.Empty;
			if (!hasEqualSign)
				return false;

			SkipAsmNameWhite();
			sb.Length = 0;
			c = PeekChar();
			if (c is '"' or '\'') {
				isQuoted = true;
				ReadQuotedAsmNameText(sb);
				value = sb.ToString();
				// Ignore what's between the quote and the end of the attribute
				while (GetAsmNameChar() != -1) {
				}
			}
			else {
				while ((c = GetAsmNameChar()) != -1)
					sb.Append((char)c);
				value = sb.ToString().Trim(asmNameWhiteSpace);
			}
			return true;
		}

		// Reads text in quotes: it ends at the quote that it starts with
		void ReadQuotedAsmNameText(StringBuilder sb) {
			int quote = ReadChar();
			while (true) {
				int c = ReadChar();
				Verify(c != -1, "Expected the end of the quoted text");
				if (c == quote)
					break;
				if (c == '\\')
					c = ReadEscapedAsmNameChar();
				sb.Append(unchecked((char)c));
			}
		}

		string ReadAssemblyNameId() {
			SkipAsmNameWhite();
			var sb = new StringBuilder();
			int c = PeekChar();
			string name;
			if (c is '"' or '\'') {
				// A name in quotes (it has a quote, or white space at its start or end, see
				// FullNameFactory.AssemblyFullName()): it ends at the same quote, and it isn't trimmed
				ReadQuotedAsmNameText(sb);
				name = sb.ToString();
			}
			else {
				while ((c = GetAsmNameChar()) != -1)
					sb.Append((char)c);
				name = sb.ToString().Trim(asmNameWhiteSpace);
			}
			Verify(name.Length > 0, "Expected an assembly name");
			return name;
		}

		// The char after a backslash: \t, \r and \n are a tab, a carriage return and a new line, every other
		// char is itself
		int ReadEscapedAsmNameChar() {
			int c = ReadChar();
			return c switch {
				't' => '\t',
				'r' => '\r',
				'n' => '\n',
				_ => c,
			};
		}

		int GetAsmNameChar() => GetAsmNameChar(out _);

		int GetAsmNameChar(out bool isEscaped) {
			isEscaped = false;
			int c = PeekChar();
			if (c == -1)
				return -1;
			switch (c) {
			case '\\':
				ReadChar();
				isEscaped = true;
				return ReadEscapedAsmNameChar();

			// Only a bracketed generic argument's assembly name ends with ']'. It's not escaped in a
			// top-level assembly name (the CLR doesn't support it there).
			case ']' when bracketedTypeDepth > 0:
			case ',':
				return -1;

			default:
				return ReadChar();
			}
		}

		internal override int GetIdChar(bool ignoreWhiteSpace, bool ignoreEqualSign) {
			int c = PeekChar();
			if (c == -1)
				return -1;
			if (ignoreWhiteSpace && char.IsWhiteSpace(unchecked((char)c)))
				return -1;
			switch (c) {
			case '\\':
				ReadChar();
				return ReadChar();

			case ',':
			case '+':
			case '&':
			case '*':
			case '[':
			case ']':
			case '=' when ignoreEqualSign:
				return -1;

			default:
				return ReadChar();
			}
		}
	}
}
