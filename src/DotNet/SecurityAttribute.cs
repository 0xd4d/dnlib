// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace dnlib.DotNet {
	/// <summary>
	/// A <c>DeclSecurity</c> security attribute
	/// </summary>
	public sealed class SecurityAttribute : ICustomAttribute {
		ITypeDefOrRef attrType;

		/// <summary>
		/// <c>true</c> if it's the XML text of a .NET Framework 1.x permission set, see <see cref="CreateFromXml"/>. The
		/// same attribute can also be in a .NET Framework 2.0 permission set (<c>false</c>), and .NET Framework doesn't
		/// treat both the same way. It's <c>null</c> if it was created with a constructor.
		/// </summary>
		internal bool? IsNet1xXml { get; set; }

		/// <summary>
		/// Gets/sets the attribute type. It's never <c>null</c>, it's the invalid type reference
		/// (see <see cref="Extensions.IsInvalid(ICodedToken?)"/>) if its name couldn't be read or if it was set to
		/// <c>null</c>.
		/// </summary>
		[AllowNull]
		public ITypeDefOrRef AttributeType {
			get => attrType;
			set => attrType = InvalidTypeDefOrRef.IfNull(value);
		}

		/// <summary>
		/// Gets the full name of the attribute type
		/// </summary>
		public string TypeFullName {
			get {
				// No name if the type isn't known
				var at = attrType;
				return at.IsInvalid() ? string.Empty : at.FullName;
			}
		}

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
		/// Creates a <see cref="SecurityAttribute"/> from an XML string. If it's the only attribute of a
		/// <see cref="DeclSecurity"/>, it's written in the .NET Framework 1.x format (the XML text). Use a constructor to
		/// create a <c>PermissionSetAttribute</c> that is written in the .NET Framework 2.0 format, like C# compilers do
		/// (or as XML text if it's a module for CLR 1.x, which can't read the other format).
		/// </summary>
		/// <param name="module">Owner module</param>
		/// <param name="xml">XML</param>
		/// <returns>A new <see cref="SecurityAttribute"/> instance</returns>
		public static SecurityAttribute CreateFromXml(ModuleDef module, string xml) {
			var attrType = module.CorLibTypes.GetTypeRef("System.Security.Permissions", "PermissionSetAttribute");
			var utf8Xml = new UTF8String(xml);
			var namedArg = new CANamedArgument(false, module.CorLibTypes.String, "XML", new CAArgument(module.CorLibTypes.String, utf8Xml));
			var list = new List<CANamedArgument> { namedArg };
			return new SecurityAttribute(attrType, list) { IsNet1xXml = true };
		}

		/// <summary>
		/// Default constructor
		/// </summary>
		public SecurityAttribute()
			: this(null, null) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="attrType">Attribute type</param>
		public SecurityAttribute(ITypeDefOrRef? attrType)
			: this(attrType, null) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="attrType">Attribute type</param>
		/// <param name="namedArguments">Named arguments that will be owned by this instance</param>
		public SecurityAttribute(ITypeDefOrRef? attrType, IList<CANamedArgument>? namedArguments) {
			this.attrType = InvalidTypeDefOrRef.IfNull(attrType);
			NamedArguments = namedArguments ?? [];
		}

		/// <inheritdoc/>
		public override string ToString() => TypeFullName;
	}
}
