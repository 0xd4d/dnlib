// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using System.Diagnostics;
using dnlib.DotNet.Emit;

namespace dnlib.DotNet.Pdb {
	/// <summary>
	/// A PDB scope
	/// </summary>
	[DebuggerDisplay("{Start} - {End}")]
	public sealed class PdbScope : IHasCustomDebugInformation {

		/// <summary>
		/// Constructor
		/// </summary>
		public PdbScope() {
		}

		/// <summary>
		/// Gets/sets the first instruction
		/// </summary>
		public Instruction? Start { get; set; }

		/// <summary>
		/// <c>true</c> if the scope was read from a PDB file and starts after the last instruction (<see cref="Start"/> is <c>null</c>)
		/// </summary>
		internal bool HasNoInstructions { get; set; }

		/// <summary>
		/// <c>true</c> if the scope has something that can't be used because <see cref="Start"/> is <c>null</c>, unless it was
		/// already like that in the PDB file that was read
		/// </summary>
		internal bool IsLostWithoutStart =>
			Start is null && !HasNoInstructions && (Variables.Count != 0 || Constants.Count != 0 || Scopes.Count != 0 || CustomDebugInfos.Count != 0);

		/// <summary>
		/// Same as <see cref="Start"/> but throws an <see cref="InvalidMetadataException"/> if it's <c>null</c>
		/// </summary>
		public Instruction StartOrThrow => OrThrowHelper.NotNull(Start, nameof(Start));

		/// <summary>
		/// Gets/sets the last instruction. It's <c>null</c> if it ends at the end of the method.
		/// </summary>
		public Instruction? End { get; set; }

		/// <summary>
		/// Gets all child scopes
		/// </summary>
		public IList<PdbScope> Scopes { get; } = [];

		/// <summary>
		/// <c>true</c> if <see cref="Scopes"/> is not empty
		/// </summary>
		public bool HasScopes => Scopes.Count > 0;

		/// <summary>
		/// Gets all locals in this scope
		/// </summary>
		public IList<PdbLocal> Variables { get; } = [];

		/// <summary>
		/// <c>true</c> if <see cref="Variables"/> is not empty
		/// </summary>
		public bool HasVariables => Variables.Count > 0;

		/// <summary>
		/// Gets all namespaces (Windows PDBs). Portable PDBs use <see cref="ImportScope"/>
		/// </summary>
		/// <remarks>The VB compiler writes the string <c>@token</c> (eg. <c>@100663297</c>) if the method has the same namespaces
		/// as another method. It's the method's token (a decimal number) in the file that was read. The writer replaces it with
		/// the method's new token, or with the method's namespaces if the method was removed.</remarks>
		public IList<string> Namespaces { get; } = [];

		/// <summary>
		/// <c>true</c> if <see cref="Namespaces"/> is not empty
		/// </summary>
		public bool HasNamespaces => Namespaces.Count > 0;

		/// <summary>
		/// Gets/sets the import scope (Portable PDBs). Windows PDBs use <see cref="Namespaces"/>
		/// </summary>
		public PdbImportScope? ImportScope { get; set; }

		/// <summary>
		/// Gets all constants
		/// </summary>
		public IList<PdbConstant> Constants { get; } = [];

		/// <summary>
		/// <c>true</c> if <see cref="Constants"/> is not empty
		/// </summary>
		public bool HasConstants => Constants.Count > 0;

		/// <inheritdoc/>
		public int HasCustomDebugInformationTag => 23;

		/// <inheritdoc/>
		public bool HasCustomDebugInfos => CustomDebugInfos.Count > 0;

		/// <summary>
		/// Gets all custom debug infos
		/// </summary>
		public IList<PdbCustomDebugInfo> CustomDebugInfos { get; } = [];
	}
}
