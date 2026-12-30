// dnlib: See LICENSE.txt for more info

using System;
using dnlib.IO;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;

namespace dnlib.DotNet {
	/// <summary>
	/// <see cref="ModuleDefMD"/> creation options. If the module is the manifest module of an assembly with more than one
	/// module, the other modules (<see cref="AssemblyDef.Modules"/>) are read with the same options, except
	/// the PDB options: the PDB of another module is loaded from disk if it's present.
	/// </summary>
	public sealed class ModuleCreationOptions {
		internal static readonly ModuleCreationOptions Default = new();

		/// <summary>
		/// Module context
		/// </summary>
		public ModuleContext? Context { get; set; }

		internal const PdbReaderOptions DefaultPdbReaderOptions = PdbReaderOptions.None;

		/// <summary>
		/// PDB reader options
		/// </summary>
		public PdbReaderOptions PdbOptions { get; set; } = DefaultPdbReaderOptions;

		/// <summary>
		/// Set it to A) the path (string) of the PDB file, B) the data (byte[]) of the PDB file or
		/// C) to an <see cref="DataReaderFactory"/> of the PDB data. The <see cref="DataReaderFactory"/> will
		/// be owned by the module: it's disposed when the module is disposed, and also if the module can't be
		/// created. You don't need to initialize <see cref="TryToLoadPdbFromDisk"/>
		/// </summary>
		public object? PdbFileOrData { get; set; }

		/// <summary>
		/// If <c>true</c>, will load the PDB file from disk if present, or an embedded portable PDB file
		/// stored in the PE file. The default value is <c>true</c>.
		/// You don't need to initialize <see cref="PdbFileOrData"/>.
		/// </summary>
		public bool TryToLoadPdbFromDisk { get; set; } = true;

		/// <summary>
		/// corlib assembly reference to use or <c>null</c> if the default one from the opened
		/// module should be used.
		/// </summary>
		public AssemblyRef? CorLibAssemblyRef { get; set; }

		/// <summary>
		/// Runtime reader kind, default is <see cref="CLRRuntimeReaderKind.CLR"/>. It should be
		/// set to <see cref="CLRRuntimeReaderKind.Mono"/> if it's an obfuscated Mono/Unity assembly.
		/// <br/>
		/// <br/>
		/// If it's an obfuscated Webcil file (<c>.wasm</c>), CoreCLR and Mono can use different data of the same file. An exception
		/// is thrown if this property or the constructor's <c>runtime</c> parameter wasn't set, else the data that this runtime
		/// uses is read. Set it to the runtime that the app uses.
		/// </summary>
		public CLRRuntimeReaderKind Runtime {
			get => SpecifiedRuntime ?? CLRRuntimeReaderKind.CLR;
			set => SpecifiedRuntime = value;
		}

		/// <summary>
		/// <see cref="Runtime"/> or <c>null</c> if it wasn't set
		/// </summary>
		internal CLRRuntimeReaderKind? SpecifiedRuntime { get; set; }

		// A module that's only loaded to read its target framework, machine and references doesn't need its PDB (a
		// hostile file's embedded PDB can be hundreds of MiB). A new instance each time, the options are mutable.
		internal static ModuleCreationOptions NoPdbOptions => new() { TryToLoadPdbFromDisk = false };

		/// <summary>
		/// Method body reader options, default is <see cref="MethodBodyReaderOptions.None"/> (all method
		/// bodies that v4.5.0 could read are read). <see cref="MethodBodyReaderOptions.NoPrefixHasNoOperand"/> is
		/// always used if <see cref="Runtime"/> is <see cref="CLRRuntimeReaderKind.CLR"/> and
		/// <see cref="MethodBodyReaderOptions.DontReadStargAsStloc"/> if it's <see cref="CLRRuntimeReaderKind.Mono"/>.
		/// </summary>
		public MethodBodyReaderOptions MethodBodyReaderOptions { get; set; } = MethodBodyReaderOptions.None;

		/// <summary>
		/// Metadata reader options, default is <see cref="MetadataReaderOptions.None"/>
		/// </summary>
		public MetadataReaderOptions MetadataReaderOptions { get; set; } = MetadataReaderOptions.None;

		/// <summary>
		/// Default constructor
		/// </summary>
		public ModuleCreationOptions() { }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="context">Module context</param>
		public ModuleCreationOptions(ModuleContext? context) => Context = context;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="runtime">Runtime reader kind, default is <see cref="CLRRuntimeReaderKind.CLR"/>. It should be
		/// set to <see cref="CLRRuntimeReaderKind.Mono"/> if it's an obfuscated Mono/Unity assembly.</param>
		public ModuleCreationOptions(CLRRuntimeReaderKind runtime) => Runtime = runtime;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="context">Module context</param>
		/// <param name="runtime">Runtime reader kind, default is <see cref="CLRRuntimeReaderKind.CLR"/>. It should be
		/// set to <see cref="CLRRuntimeReaderKind.Mono"/> if it's an obfuscated Mono/Unity assembly.</param>
		public ModuleCreationOptions(ModuleContext? context, CLRRuntimeReaderKind runtime) {
			Context = context;
			Runtime = runtime;
		}
	}

	/// <summary>
	/// Metadata reader options: differences between versions of a runtime, see also <see cref="CLRRuntimeReaderKind"/>
	/// </summary>
	[Flags]
	public enum MetadataReaderOptions {
		/// <summary>
		/// No option is enabled
		/// </summary>
		None                         = 0,

		/// <summary>
		/// Types and members that are marked as deleted (their name starts with <c>_Deleted</c>) are types and members
		/// like all others, like in .NET 12. By default, they're not in any list (eg. <see cref="ModuleDef.Types"/>),
		/// like in .NET Framework and .NET 11 and earlier. Only uncompressed metadata (the <c>#-</c> stream) can have
		/// deleted rows.
		/// </summary>
		ShowDeletedRows              = 0x00000001,
	}

	/// <summary>
	/// Runtime reader kind
	/// </summary>
	public enum CLRRuntimeReaderKind {
		/// <summary>
		/// Microsoft's CLRs (.NET Framework, .NET Core)
		/// </summary>
		CLR,

		/// <summary>
		/// Mono's CLR (Mono, Unity)
		/// </summary>
		Mono,
	}
}
