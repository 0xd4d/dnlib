// dnlib: See LICENSE.txt for more info

using System.Diagnostics.CodeAnalysis;

namespace dnlib.DotNet.Resources {
	/// <summary>
	/// Resource element
	/// </summary>
	public sealed class ResourceElement {

		/// <summary>
		/// Name of resource. It's <c>""</c> until it's set, or if it's set to <c>null</c>.
		/// </summary>
		[AllowNull]
		public string Name {
			get;
			set => field = value ?? "";
		} = "";

		/// <summary>
		/// Data of resource. If it hasn't been set (or if it's <c>null</c>), getting it returns (and stores) a new
		/// <see cref="BuiltInResourceData"/> with <see cref="ResourceTypeCode.Null"/>.
		/// </summary>
		[AllowNull]
		public IResourceData ResourceData {
			get => field ??= new BuiltInResourceData(ResourceTypeCode.Null, null);
			set;
		}

		/// <summary>
		/// Default constructor
		/// </summary>
		public ResourceElement() {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name of resource</param>
		/// <param name="resourceData">Data of resource</param>
		public ResourceElement(string name, IResourceData resourceData) {
			Name = name;
			ResourceData = resourceData;
		}

		/// <inheritdoc/>
		public override string ToString() => $"N: {Name}, V: {ResourceData}";
	}
}
