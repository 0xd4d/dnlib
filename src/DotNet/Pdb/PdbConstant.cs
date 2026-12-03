// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace dnlib.DotNet.Pdb {
	/// <summary>
	/// A constant in a method scope, eg. "const int SomeConstant = 123;"
	/// </summary>
	public sealed class PdbConstant : IHasCustomDebugInformation {
		string name = string.Empty;
		TypeSig? type;
		object? value;

		/// <summary>
		/// Gets/sets the name
		/// </summary>
		[AllowNull]
		public string Name {
			get => name;
			set => name = value ?? string.Empty;
		}

		/// <summary>
		/// Gets/sets the type of the constant
		/// </summary>
		public TypeSig? Type {
			get => type;
			set => type = value;
		}

		/// <summary>
		/// Gets/sets the value of the constant
		/// </summary>
		public object? Value {
			get => value;
			set => this.value = value;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		public PdbConstant() {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name of constant</param>
		/// <param name="type">Type of constant</param>
		/// <param name="value">Constant value</param>
		public PdbConstant(string? name, TypeSig? type, object? value) {
			this.name = name ?? string.Empty;
			this.type = type;
			this.value = value;
		}

		/// <inheritdoc/>
		public int HasCustomDebugInformationTag => 25;

		/// <inheritdoc/>
		public bool HasCustomDebugInfos => CustomDebugInfos.Count > 0;

		/// <summary>
		/// Gets all custom debug infos
		/// </summary>
		public IList<PdbCustomDebugInfo> CustomDebugInfos => customDebugInfos;
		readonly IList<PdbCustomDebugInfo> customDebugInfos = new List<PdbCustomDebugInfo>();

		/// <summary>
		/// ToString()
		/// </summary>
		/// <returns></returns>
		public override string ToString() {
			var type = Type;
			var value = Value;
			string typeString = type is null ? "" : type.ToString();
			string valueString = value is null ? "null" : $"{value} ({value.GetType().FullName})";
			return $"{typeString} {Name} = {valueString}";
		}
	}
}
