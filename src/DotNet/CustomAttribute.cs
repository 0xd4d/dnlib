// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace dnlib.DotNet {
	/// <summary>
	/// A custom attribute
	/// </summary>
	public sealed class CustomAttribute : ICustomAttribute {
		ICustomAttributeType ctor;
		readonly byte[]? rawData;

		/// <summary>
		/// Gets/sets the custom attribute constructor. It's never <c>null</c>, it's the invalid method reference
		/// (see <see cref="Extensions.IsInvalid(ICodedToken?)"/>) if it couldn't be read or if it was set to
		/// <c>null</c>. <see cref="AttributeType"/> is then <c>null</c>.
		/// </summary>
		[AllowNull]
		public ICustomAttributeType Constructor {
			get => ctor;
			set => ctor = InvalidMethodDefOrRef.IfNull(value);
		}

		/// <summary>
		/// Gets the attribute type
		/// </summary>
		public ITypeDefOrRef? AttributeType => ctor.DeclaringType;

		/// <summary>
		/// Gets the full name of the attribute type
		/// </summary>
		public string TypeFullName {
			get {
				if (ctor is MemberRef mrCtor)
					return mrCtor.GetDeclaringTypeFullName() ?? string.Empty;

				if (ctor is MethodDef mdCtor) {
					var declType = mdCtor.DeclaringType;
					if (declType is not null)
						return declType.FullName;
				}

				return string.Empty;
			}
		}

		/// <summary>
		/// Gets the name of the attribute type
		/// </summary>
		internal string TypeName {
			get {
				if (ctor is MemberRef mrCtor)
					return mrCtor.GetDeclaringTypeName() ?? string.Empty;

				if (ctor is MethodDef mdCtor) {
					var declType = mdCtor.DeclaringType;
					if (declType is not null)
						return declType.Name;
				}

				return string.Empty;
			}
		}

		/// <summary>
		/// Checks whether <paramref name="fullName"/> is the full name of the attribute type. If the attribute type
		/// is a generic instance type (eg. <c>MyAttribute`1&lt;System.Int32&gt;</c>), the full name of its generic
		/// type (eg. <c>MyAttribute`1</c>) also matches.
		/// </summary>
		/// <param name="fullName">Full name of a custom attribute type</param>
		internal bool IsType(string fullName) {
			if (TryGetGenericInstSig(out var gis)) {
				var genericType = gis.GenericType;
				if (genericType is not null && fullName.EndsWith(genericType.TypeName, StringComparison.Ordinal) && genericType.FullName == fullName)
					return true;
				return fullName.Length > 0 && fullName[fullName.Length - 1] == '>' && TypeFullName == fullName;
			}
			return fullName.EndsWith(TypeName, StringComparison.Ordinal) && TypeFullName == fullName;
		}

		/// <summary>
		/// The generic type (eg. <c>MyAttribute`1</c>) if the attribute type is a generic instance type, else <c>null</c>
		/// </summary>
		internal ITypeDefOrRef? GenericAttributeType => TryGetGenericInstSig(out var gis) ? gis.GenericType?.TypeDefOrRef : null;

		bool TryGetGenericInstSig([NotNullWhen(true)] out GenericInstSig? gis) {
			gis = ctor is MemberRef { Class: TypeSpec { TypeSig: var typeSig } } ? typeSig.RemovePinnedAndModifiers() as GenericInstSig : null;
			return gis is not null;
		}

		/// <summary>
		/// <c>true</c> if the raw custom attribute blob hasn't been parsed
		/// </summary>
		[MemberNotNullWhen(true, nameof(RawData), nameof(rawData))]
		public bool IsRawBlob => rawData is not null;

		/// <summary>
		/// Gets the raw custom attribute blob or <c>null</c> if the CA was successfully parsed.
		/// </summary>
		public byte[]? RawData => rawData;

		/// <summary>
		/// <c>true</c> if <see cref="RawData"/> has the value of an enum whose type was changed after the module was loaded
		/// </summary>
		internal bool HasOldEnumValue { get; set; }

		/// <summary>
		/// Gets all constructor arguments
		/// </summary>
		public IList<CAArgument> ConstructorArguments { get; }

		/// <summary>
		/// <c>true</c> if <see cref="ConstructorArguments"/> is not empty
		/// </summary>
		public bool HasConstructorArguments => ConstructorArguments.Count > 0;

		/// <summary>
		/// Gets all named arguments (field and property values)
		/// </summary>
		public IList<CANamedArgument> NamedArguments { get; }

		/// <summary>
		/// <c>true</c> if <see cref="NamedArguments"/> is not empty
		/// </summary>
		public bool HasNamedArguments => NamedArguments.Count > 0;

		/// <summary>
		/// Gets all <see cref="CANamedArgument"/>s that are field arguments
		/// </summary>
		public IEnumerable<CANamedArgument> Fields {
			get {
				var namedArguments = NamedArguments;
				int count = namedArguments.Count;
				for (int i = 0; i < count; i++) {
					var namedArg = namedArguments[i];
					if (namedArg.IsField)
						yield return namedArg;
				}
			}
		}

		/// <summary>
		/// Gets all <see cref="CANamedArgument"/>s that are property arguments
		/// </summary>
		public IEnumerable<CANamedArgument> Properties {
			get {
				var namedArguments = NamedArguments;
				int count = namedArguments.Count;
				for (int i = 0; i < count; i++) {
					var namedArg = namedArguments[i];
					if (namedArg.IsProperty)
						yield return namedArg;
				}
			}
		}

		/// <summary>
		/// Gets the #Blob offset or 0 if unknown
		/// </summary>
		public uint BlobOffset { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="ctor">Custom attribute constructor</param>
		/// <param name="rawData">Raw custom attribute blob</param>
		public CustomAttribute(ICustomAttributeType? ctor, byte[]? rawData)
			: this(ctor, null, null, 0) => this.rawData = rawData;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="ctor">Custom attribute constructor</param>
		public CustomAttribute(ICustomAttributeType? ctor)
			: this(ctor, null, null, 0) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="ctor">Custom attribute constructor</param>
		/// <param name="arguments">Constructor arguments or <c>null</c> if none</param>
		public CustomAttribute(ICustomAttributeType? ctor, IEnumerable<CAArgument>? arguments)
			: this(ctor, arguments, null) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="ctor">Custom attribute constructor</param>
		/// <param name="namedArguments">Named arguments or <c>null</c> if none</param>
		public CustomAttribute(ICustomAttributeType? ctor, IEnumerable<CANamedArgument>? namedArguments)
			: this(ctor, null, namedArguments) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="ctor">Custom attribute constructor</param>
		/// <param name="arguments">Constructor arguments or <c>null</c> if none</param>
		/// <param name="namedArguments">Named arguments or <c>null</c> if none</param>
		public CustomAttribute(ICustomAttributeType? ctor, IEnumerable<CAArgument>? arguments, IEnumerable<CANamedArgument>? namedArguments)
			: this(ctor, arguments, namedArguments, 0) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="ctor">Custom attribute constructor</param>
		/// <param name="arguments">Constructor arguments or <c>null</c> if none</param>
		/// <param name="namedArguments">Named arguments or <c>null</c> if none</param>
		/// <param name="caBlobOffset">Original custom attribute #Blob offset or 0</param>
		public CustomAttribute(ICustomAttributeType? ctor, IEnumerable<CAArgument>? arguments, IEnumerable<CANamedArgument>? namedArguments, uint caBlobOffset) {
			this.ctor = InvalidMethodDefOrRef.IfNull(ctor);
			ConstructorArguments = arguments is null ? [] : new List<CAArgument>(arguments);
			NamedArguments = namedArguments is null ? [] : new List<CANamedArgument>(namedArguments);
			BlobOffset = caBlobOffset;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="ctor">Custom attribute constructor</param>
		/// <param name="arguments">Constructor arguments. The list is now owned by this instance.</param>
		/// <param name="namedArguments">Named arguments. The list is now owned by this instance.</param>
		/// <param name="caBlobOffset">Original custom attribute #Blob offset or 0</param>
		internal CustomAttribute(ICustomAttributeType? ctor, List<CAArgument>? arguments, List<CANamedArgument>? namedArguments, uint caBlobOffset) {
			this.ctor = InvalidMethodDefOrRef.IfNull(ctor);
			ConstructorArguments = arguments ?? [];
			NamedArguments = namedArguments ?? [];
			BlobOffset = caBlobOffset;
		}

		/// <summary>
		/// Gets the field named <paramref name="name"/>
		/// </summary>
		/// <param name="name">Name of field</param>
		/// <returns>A <see cref="CANamedArgument"/> instance or <c>null</c> if not found</returns>
		public CANamedArgument? GetField(string name) => GetNamedArgument(name, true);

		/// <summary>
		/// Gets the field named <paramref name="name"/>
		/// </summary>
		/// <param name="name">Name of field</param>
		/// <returns>A <see cref="CANamedArgument"/> instance or <c>null</c> if not found</returns>
		public CANamedArgument? GetField(UTF8String name) => GetNamedArgument(name, true);

		/// <summary>
		/// Gets the property named <paramref name="name"/>
		/// </summary>
		/// <param name="name">Name of property</param>
		/// <returns>A <see cref="CANamedArgument"/> instance or <c>null</c> if not found</returns>
		public CANamedArgument? GetProperty(string name) => GetNamedArgument(name, false);

		/// <summary>
		/// Gets the property named <paramref name="name"/>
		/// </summary>
		/// <param name="name">Name of property</param>
		/// <returns>A <see cref="CANamedArgument"/> instance or <c>null</c> if not found</returns>
		public CANamedArgument? GetProperty(UTF8String name) => GetNamedArgument(name, false);

		/// <summary>
		/// Gets the property/field named <paramref name="name"/>. If there's more than one, it's the last one: the runtime
		/// sets them in that order.
		/// </summary>
		/// <param name="name">Name of property/field</param>
		/// <param name="isField"><c>true</c> if it's a field, <c>false</c> if it's a property</param>
		/// <returns>A <see cref="CANamedArgument"/> instance or <c>null</c> if not found</returns>
		public CANamedArgument? GetNamedArgument(string name, bool isField) {
			var namedArguments = NamedArguments;
			for (int i = namedArguments.Count - 1; i >= 0; i--) {
				var namedArg = namedArguments[i];
				if (namedArg is not null && namedArg.IsField == isField && UTF8String.ToSystemStringOrEmpty(namedArg.Name) == name)
					return namedArg;
			}
			return null;
		}

		/// <summary>
		/// Gets the property/field named <paramref name="name"/>. If there's more than one, it's the last one: the runtime
		/// sets them in that order.
		/// </summary>
		/// <param name="name">Name of property/field</param>
		/// <param name="isField"><c>true</c> if it's a field, <c>false</c> if it's a property</param>
		/// <returns>A <see cref="CANamedArgument"/> instance or <c>null</c> if not found</returns>
		public CANamedArgument? GetNamedArgument(UTF8String name, bool isField) {
			var namedArguments = NamedArguments;
			for (int i = namedArguments.Count - 1; i >= 0; i--) {
				var namedArg = namedArguments[i];
				if (namedArg is not null && namedArg.IsField == isField && UTF8String.Equals(namedArg.Name, name))
					return namedArg;
			}
			return null;
		}

		/// <inheritdoc/>
		public override string ToString() => TypeFullName;
	}

	/// <summary>
	/// A custom attribute constructor argument
	/// </summary>
	public struct CAArgument : ICloneable {
		TypeSig? type;
		object? value;

		/// <summary>
		/// Gets/sets the argument type. It's never <c>null</c>, it's the invalid type (see <see cref="TypeSig.IsInvalid"/>)
		/// if it was set to <c>null</c> or never set.
		/// </summary>
		[AllowNull]
		public TypeSig Type {
			// It's null in a default(CAArgument)
			readonly get => InvalidTypeSig.IfNull(type);
			set => type = value;
		}

		/// <summary>
		/// Gets/sets the argument value
		/// </summary>
		public object? Value {
			readonly get => value;
			set => this.value = value;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="type">Argument type</param>
		public CAArgument(TypeSig? type) {
			this.type = type;
			value = null;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="type">Argument type</param>
		/// <param name="value">Argument value</param>
		public CAArgument(TypeSig? type, object? value) {
			this.type = type;
			this.value = value;
		}

		readonly object ICloneable.Clone() => Clone();

		/// <summary>
		/// Clones this instance and any <see cref="CAArgument"/>s and <see cref="CANamedArgument"/>s
		/// referenced from this instance.
		/// </summary>
		/// <returns></returns>
		public readonly CAArgument Clone() {
			var value = this.value;
			if (value is CAArgument argument)
				value = argument.Clone();
			else if (value is IList<CAArgument> args) {
				var newArgs = new List<CAArgument>(args.Count);
				int count = args.Count;
				for (int i = 0; i < count; i++) {
					var arg = args[i];
					newArgs.Add(arg.Clone());
				}
				value = newArgs;
			}
			return new CAArgument(type, value);
		}

		/// <inheritdoc/>
		public override readonly string ToString() => $"{value ?? "null"} ({InvalidTypeSig.ToNull(type)})";
	}

	/// <summary>
	/// A custom attribute field/property argument
	/// </summary>
	public sealed class CANamedArgument : ICloneable {
		TypeSig type = InvalidTypeSig.Instance;
		CAArgument argument;

		/// <summary>
		/// <c>true</c> if it's a field
		/// </summary>
		public bool IsField { get; set; }

		/// <summary>
		/// <c>true</c> if it's a property
		/// </summary>
		public bool IsProperty {
			get => !IsField;
			set => IsField = !value;
		}

		/// <summary>
		/// Gets/sets the field/property type. It's never <c>null</c>, it's the invalid type (see <see cref="TypeSig.IsInvalid"/>)
		/// if it was set to <c>null</c> or never set.
		/// </summary>
		[AllowNull]
		public TypeSig Type {
			get => type;
			set => type = InvalidTypeSig.IfNull(value);
		}

		/// <summary>
		/// Gets/sets the property/field name
		/// </summary>
		public UTF8String? Name { get; set; }

		/// <summary>
		/// Gets/sets the argument
		/// </summary>
		public CAArgument Argument {
			get => argument;
			set => argument = value;
		}

		/// <summary>
		/// Gets/sets the argument type. It's never <c>null</c>, it's the invalid type (see <see cref="TypeSig.IsInvalid"/>)
		/// if it was set to <c>null</c> or never set.
		/// </summary>
		[AllowNull]
		public TypeSig ArgumentType {
			get => argument.Type;
			set => argument.Type = value;
		}

		/// <summary>
		/// Gets/sets the argument value
		/// </summary>
		public object? Value {
			get => argument.Value;
			set => argument.Value = value;
		}

		/// <summary>
		/// Default constructor
		/// </summary>
		public CANamedArgument() {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="isField"><c>true</c> if field, <c>false</c> if property</param>
		public CANamedArgument(bool isField) => IsField = isField;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="isField"><c>true</c> if field, <c>false</c> if property</param>
		/// <param name="type">Field/property type</param>
		public CANamedArgument(bool isField, TypeSig? type) {
			IsField = isField;
			this.type = InvalidTypeSig.IfNull(type);
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="isField"><c>true</c> if field, <c>false</c> if property</param>
		/// <param name="type">Field/property type</param>
		/// <param name="name">Name of field/property</param>
		public CANamedArgument(bool isField, TypeSig? type, UTF8String? name) {
			IsField = isField;
			this.type = InvalidTypeSig.IfNull(type);
			Name = name;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="isField"><c>true</c> if field, <c>false</c> if property</param>
		/// <param name="type">Field/property type</param>
		/// <param name="name">Name of field/property</param>
		/// <param name="argument">Field/property argument</param>
		public CANamedArgument(bool isField, TypeSig? type, UTF8String? name, CAArgument argument) {
			IsField = isField;
			this.type = InvalidTypeSig.IfNull(type);
			Name = name;
			this.argument = argument;
		}

		object ICloneable.Clone() => Clone();

		/// <summary>
		/// Clones this instance and any <see cref="CAArgument"/>s referenced from this instance.
		/// </summary>
		/// <returns></returns>
		public CANamedArgument Clone() => new(IsField, type, Name, argument.Clone());

		/// <inheritdoc/>
		public override string ToString() =>
			// No text for a type that isn't known
			$"({(IsField ? "field" : "property")}) {InvalidTypeSig.ToNull(type)} {Name} = {Value ?? "null"} ({InvalidTypeSig.ToNull(ArgumentType)})";
	}
}
