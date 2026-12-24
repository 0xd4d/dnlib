// dnlib: See LICENSE.txt for more info

using System;
using System.Diagnostics;
using System.Text;

namespace dnlib.DotNet {
	/// <summary>
	/// Contains the name and ordinal of a method that gets exported to unmanaged code.
	/// </summary>
	[DebuggerDisplay("{Ordinal} {Name} {Options}")]
	public sealed class MethodExportInfo {
		const MethodExportInfoOptions DefaultOptions = MethodExportInfoOptions.FromUnmanaged;

		/// <summary>
		/// Gets the ordinal or null. If it's null, the export gets an unused ordinal. If both
		/// <see cref="Name"/> and <see cref="Ordinal"/> are set, the method is exported by name and by ordinal.
		/// </summary>
		public ushort? Ordinal { get; set; }

		/// <summary>
		/// Gets the name. If it's null, and <see cref="Ordinal"/> is also null, the name of the method
		/// (<see cref="MethodDef.Name"/>) is used as the exported name.
		/// </summary>
		public string? Name { get; set; }

		/// <summary>
		/// Gets the options
		/// </summary>
		public MethodExportInfoOptions Options { get; set; }

		/// <summary>
		/// Constructor
		/// </summary>
		public MethodExportInfo() => Options = DefaultOptions;

		/// <summary>
		/// A name that was read. A name can have any bytes (eg. it was compiled with an ANSI code page), and if they're not
		/// valid UTF-8, they can't be created from the string. Many exports can use the same name, so it's only decoded once.
		/// </summary>
		internal sealed class OriginalName {
			public readonly string Name;
			// null if the name is valid UTF-8
			public readonly byte[]? Bytes;

			/// <param name="nameBytes">Name without the terminating zero</param>
			public OriginalName(byte[] nameBytes) {
				Name = Encoding.UTF8.GetString(nameBytes);
				if (!Utils.Equals(Encoding.UTF8.GetBytes(Name), nameBytes))
					Bytes = nameBytes;
			}
		}
		OriginalName? originalName;

		internal void SetName(OriginalName name) {
			Name = name.Name;
			originalName = name;
		}

		internal void CopyName(MethodExportInfo other) {
			Name = other.Name;
			originalName = other.originalName;
		}

		// null if the name was changed or if it's valid UTF-8
		byte[]? OriginalNameBytes => originalName?.Bytes is byte[] bytes && Name == originalName.Name ? bytes : null;

		/// <summary>
		/// Checks whether both names have the same bytes. Different names can have the same string if they're not valid UTF-8.
		/// </summary>
		internal bool HasSameName(MethodExportInfo other) =>
			Name == other.Name && Utils.Equals(OriginalNameBytes, other.OriginalNameBytes);

		/// <summary>
		/// Gets the bytes of <see cref="Name"/> (it can't be <c>null</c>) without a terminating zero. It's the original bytes if
		/// the name wasn't changed.
		/// </summary>
		internal byte[] GetNameBytes() => OriginalNameBytes ?? Encoding.UTF8.GetBytes(Name!);

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name or null to export by ordinal</param>
		public MethodExportInfo(string? name) {
			Options = DefaultOptions;
			Name = name;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="ordinal">Ordinal</param>
		public MethodExportInfo(ushort ordinal) {
			Options = DefaultOptions;
			Ordinal = ordinal;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name or null to export by ordinal only</param>
		/// <param name="ordinal">Ordinal or null to use an unused ordinal</param>
		public MethodExportInfo(string? name, ushort? ordinal) {
			Options = DefaultOptions;
			Name = name;
			Ordinal = ordinal;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name or null to export by ordinal only</param>
		/// <param name="ordinal">Ordinal or null to use an unused ordinal</param>
		/// <param name="options">Options</param>
		public MethodExportInfo(string? name, ushort? ordinal, MethodExportInfoOptions options) {
			Options = options;
			Name = name;
			Ordinal = ordinal;
		}
	}

	/// <summary>
	/// Exported method options
	/// </summary>
	[Flags]
	public enum MethodExportInfoOptions {
		/// <summary>
		/// No bit is set
		/// </summary>
		None                            = 0,

		/// <summary>
		/// Transition from unmanaged code
		/// </summary>
		FromUnmanaged                   = 0x00000001,

		/// <summary>
		/// Also retain app domain
		/// </summary>
		FromUnmanagedRetainAppDomain    = 0x00000002,

		/// <summary>
		/// Call most derived method
		/// </summary>
		CallMostDerived                 = 0x00000004,
	}
}
