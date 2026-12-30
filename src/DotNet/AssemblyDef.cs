// dnlib: See LICENSE.txt for more info

using System;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Threading;
using dnlib.Utils;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using System.Text.RegularExpressions;
using dnlib.DotNet.Pdb;
using dnlib.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace dnlib.DotNet {
	/// <summary>
	/// A high-level representation of a row in the Assembly table
	/// </summary>
	public abstract class AssemblyDef : IHasCustomAttribute, IHasDeclSecurity, IHasCustomDebugInformation, IAssembly, IListListener<ModuleDef>, ITypeDefFinder, IDnlibDef {
		/// <summary>
		/// The row id in its table
		/// </summary>
		protected uint rid;

		/// <inheritdoc/>
		public MDToken MDToken => new(Table.Assembly, rid);

		/// <inheritdoc/>
		public uint Rid {
			get => rid;
			set => rid = value;
		}

		/// <inheritdoc/>
		public int HasCustomAttributeTag => 14;

		/// <inheritdoc/>
		public int HasDeclSecurityTag => 2;

		/// <summary>
		/// From column Assembly.HashAlgId
		/// </summary>
		public AssemblyHashAlgorithm HashAlgorithm {
			get => hashAlgorithm;
			set => hashAlgorithm = value;
		}
		/// <summary/>
		protected AssemblyHashAlgorithm hashAlgorithm;

		/// <summary>
		/// From columns Assembly.MajorVersion, Assembly.MinorVersion, Assembly.BuildNumber,
		/// Assembly.RevisionNumber.
		/// </summary>
		/// <exception cref="ArgumentNullException">If <paramref name="value"/> is <c>null</c></exception>
		public Version Version {
			get => version;
			set => version = value ?? throw new ArgumentNullException(nameof(value));
		}
		/// <summary/>
		protected Version version = null!;

		/// <summary>
		/// From column Assembly.Flags
		/// </summary>
		public AssemblyAttributes Attributes {
			get => unchecked((AssemblyAttributes)attributes);
			set => attributes = unchecked((int)value);
		}
		/// <summary>Attributes</summary>
		protected int attributes;

		/// <summary>
		/// From column Assembly.PublicKey
		/// </summary>
		/// <remarks>An empty <see cref="PublicKey"/> is created if the caller writes <c>null</c></remarks>
		[AllowNull]
		public PublicKey PublicKey {
			get => publicKey;
			set => publicKey = value ?? new PublicKey();
		}
		/// <summary/>
		protected PublicKey publicKey = null!;

		/// <summary>
		/// Gets the public key token which is calculated from <see cref="PublicKey"/>
		/// </summary>
		public PublicKeyToken? PublicKeyToken => publicKey.Token;

		/// <summary>
		/// From column Assembly.Name
		/// </summary>
		[AllowNull]
		public UTF8String Name {
			get => name;
			set => name = UTF8String.EmptyIfNull(value);
		}
		/// <summary>Name. Never <c>null</c>: a subclass that writes it must use <see cref="UTF8String.Empty"/> instead of <c>null</c></summary>
		protected UTF8String name = UTF8String.Empty;

		/// <summary>
		/// From column Assembly.Locale
		/// </summary>
		[AllowNull]
		public UTF8String Culture {
			get => culture;
			set => culture = UTF8String.EmptyIfNull(value);
		}
		/// <summary>Name. Never <c>null</c>: a subclass that writes it must use <see cref="UTF8String.Empty"/> instead of <c>null</c></summary>
		protected UTF8String culture = UTF8String.Empty;

		/// <inheritdoc/>
		public IList<DeclSecurity> DeclSecurities {
			get {
				if (declSecurities is null)
					InitializeDeclSecurities();
				return declSecurities;
			}
		}
		/// <summary/>
		protected IList<DeclSecurity>? declSecurities;
		/// <summary>Initializes <see cref="declSecurities"/></summary>
		[MemberNotNull(nameof(declSecurities))]
		protected virtual void InitializeDeclSecurities() =>
			Interlocked.CompareExchange(ref declSecurities, [], null);

		/// <inheritdoc/>
		public PublicKeyBase PublicKeyOrToken => publicKey;

		/// <inheritdoc/>
		public string FullName => GetFullNameWithPublicKeyToken();

		/// <inheritdoc/>
		public string FullNameToken => GetFullNameWithPublicKeyToken();

		/// <summary>
		/// Gets all modules. The first module is always the <see cref="ManifestModule"/>.
		/// </summary>
		public IList<ModuleDef> Modules {
			get {
				if (modules is null)
					InitializeModules();
				return modules;
			}
		}
		/// <summary/>
		protected LazyList<ModuleDef>? modules;
		/// <summary>Initializes <see cref="modules"/></summary>
		[MemberNotNull(nameof(modules))]
		protected virtual void InitializeModules() =>
			Interlocked.CompareExchange(ref modules, new(this), null);

		/// <summary>
		/// Gets all custom attributes
		/// </summary>
		public CustomAttributeCollection CustomAttributes {
			get {
				if (customAttributes is null)
					InitializeCustomAttributes();
				return customAttributes;
			}
		}
		/// <summary/>
		protected CustomAttributeCollection? customAttributes;
		/// <summary>Initializes <see cref="customAttributes"/></summary>
		[MemberNotNull(nameof(customAttributes))]
		protected virtual void InitializeCustomAttributes() =>
			Interlocked.CompareExchange(ref customAttributes, [], null);

		/// <inheritdoc/>
		public bool HasCustomAttributes => CustomAttributes.Count > 0;


		/// <inheritdoc/>
		public int HasCustomDebugInformationTag => 14;

		/// <inheritdoc/>
		public bool HasCustomDebugInfos => CustomDebugInfos.Count > 0;

		/// <summary>
		/// Gets all custom debug infos
		/// </summary>
		public IList<PdbCustomDebugInfo> CustomDebugInfos {
			get {
				if (customDebugInfos is null)
					InitializeCustomDebugInfos();
				return customDebugInfos;
			}
		}
		/// <summary/>
		protected IList<PdbCustomDebugInfo>? customDebugInfos;
		/// <summary>Initializes <see cref="customDebugInfos"/></summary>
		[MemberNotNull(nameof(customDebugInfos))]
		protected virtual void InitializeCustomDebugInfos() =>
			Interlocked.CompareExchange(ref customDebugInfos, [], null);
		/// <inheritdoc/>
		public bool HasDeclSecurities => DeclSecurities.Count > 0;

		/// <summary>
		/// <c>true</c> if <see cref="Modules"/> is not empty
		/// </summary>
		public bool HasModules => Modules.Count > 0;

		/// <summary>
		/// Gets the manifest (main) module. This is always the first module in <see cref="Modules"/>.
		/// <c>null</c> is returned if <see cref="Modules"/> is empty.
		/// </summary>
		public ModuleDef? ManifestModule => Modules.Count == 0 ? null : Modules[0];

		/// <summary>
		/// Same as <see cref="ManifestModule"/> but throws a <see cref="NullValueException"/> if it's <c>null</c>: an assembly has no manifest module until a module is added to <see cref="Modules"/>
		/// </summary>
		public ModuleDef ManifestModuleOrThrow => OrThrowHelper.NotNullOptional(ManifestModule, nameof(ManifestModule));

		/// <summary>
		/// Modify <see cref="attributes"/> property: <see cref="attributes"/> =
		/// (<see cref="attributes"/> &amp; <paramref name="andMask"/>) | <paramref name="orMask"/>.
		/// </summary>
		/// <param name="andMask">Value to <c>AND</c></param>
		/// <param name="orMask">Value to OR</param>
		void ModifyAttributes(AssemblyAttributes andMask, AssemblyAttributes orMask) =>
			attributes = (attributes & unchecked((int)andMask)) | unchecked((int)orMask);

		/// <summary>
		/// Set or clear flags in <see cref="attributes"/>
		/// </summary>
		/// <param name="set"><c>true</c> if flags should be set, <c>false</c> if flags should
		/// be cleared</param>
		/// <param name="flags">Flags to set or clear</param>
		void ModifyAttributes(bool set, AssemblyAttributes flags) {
			if (set)
				attributes |= unchecked((int)flags);
			else
				attributes &= ~unchecked((int)flags);
		}

		/// <summary>
		/// Gets/sets the <see cref="AssemblyAttributes.PublicKey"/> bit
		/// </summary>
		public bool HasPublicKey {
			get => (unchecked((AssemblyAttributes)attributes) & AssemblyAttributes.PublicKey) != 0;
			set => ModifyAttributes(value, AssemblyAttributes.PublicKey);
		}

		/// <summary>
		/// Gets/sets the processor architecture
		/// </summary>
		public AssemblyAttributes ProcessorArchitecture {
			get => unchecked((AssemblyAttributes)attributes) & AssemblyAttributes.PA_Mask;
			set => ModifyAttributes(~AssemblyAttributes.PA_Mask, value & AssemblyAttributes.PA_Mask);
		}

		/// <summary>
		/// Gets/sets the processor architecture
		/// </summary>
		public AssemblyAttributes ProcessorArchitectureFull {
			get => unchecked((AssemblyAttributes)attributes) & AssemblyAttributes.PA_FullMask;
			set => ModifyAttributes(~AssemblyAttributes.PA_FullMask, value & AssemblyAttributes.PA_FullMask);
		}

		/// <summary>
		/// <c>true</c> if unspecified processor architecture
		/// </summary>
		public bool IsProcessorArchitectureNone => (unchecked((AssemblyAttributes)attributes) & AssemblyAttributes.PA_Mask) == AssemblyAttributes.PA_None;

		/// <summary>
		/// <c>true</c> if neutral (PE32) architecture
		/// </summary>
		public bool IsProcessorArchitectureMSIL => (unchecked((AssemblyAttributes)attributes) & AssemblyAttributes.PA_Mask) == AssemblyAttributes.PA_MSIL;

		/// <summary>
		/// <c>true</c> if x86 (PE32) architecture
		/// </summary>
		public bool IsProcessorArchitectureX86 => (unchecked((AssemblyAttributes)attributes) & AssemblyAttributes.PA_Mask) == AssemblyAttributes.PA_x86;

		/// <summary>
		/// <c>true</c> if IA-64 (PE32+) architecture
		/// </summary>
		public bool IsProcessorArchitectureIA64 => (unchecked((AssemblyAttributes)attributes) & AssemblyAttributes.PA_Mask) == AssemblyAttributes.PA_IA64;

		/// <summary>
		/// <c>true</c> if x64 (PE32+) architecture
		/// </summary>
		public bool IsProcessorArchitectureX64 => (unchecked((AssemblyAttributes)attributes) & AssemblyAttributes.PA_Mask) == AssemblyAttributes.PA_AMD64;

		/// <summary>
		/// <c>true</c> if ARM (PE32) architecture
		/// </summary>
		public bool IsProcessorArchitectureARM => (unchecked((AssemblyAttributes)attributes) & AssemblyAttributes.PA_Mask) == AssemblyAttributes.PA_ARM;

		/// <summary>
		/// <c>true</c> if eg. reference assembly (not runnable)
		/// </summary>
		public bool IsProcessorArchitectureNoPlatform => (unchecked((AssemblyAttributes)attributes) & AssemblyAttributes.PA_Mask) == AssemblyAttributes.PA_NoPlatform;

		/// <summary>
		/// Gets/sets the <see cref="AssemblyAttributes.PA_Specified"/> bit
		/// </summary>
		public bool IsProcessorArchitectureSpecified {
			get => (unchecked((AssemblyAttributes)attributes) & AssemblyAttributes.PA_Specified) != 0;
			set => ModifyAttributes(value, AssemblyAttributes.PA_Specified);
		}

		/// <summary>
		/// Gets/sets the <see cref="AssemblyAttributes.EnableJITcompileTracking"/> bit
		/// </summary>
		public bool EnableJITcompileTracking {
			get => (unchecked((AssemblyAttributes)attributes) & AssemblyAttributes.EnableJITcompileTracking) != 0;
			set => ModifyAttributes(value, AssemblyAttributes.EnableJITcompileTracking);
		}

		/// <summary>
		/// Gets/sets the <see cref="AssemblyAttributes.DisableJITcompileOptimizer"/> bit
		/// </summary>
		public bool DisableJITcompileOptimizer {
			get => (unchecked((AssemblyAttributes)attributes) & AssemblyAttributes.DisableJITcompileOptimizer) != 0;
			set => ModifyAttributes(value, AssemblyAttributes.DisableJITcompileOptimizer);
		}

		/// <summary>
		/// Gets/sets the <see cref="AssemblyAttributes.Retargetable"/> bit
		/// </summary>
		public bool IsRetargetable {
			get => (unchecked((AssemblyAttributes)attributes) & AssemblyAttributes.Retargetable) != 0;
			set => ModifyAttributes(value, AssemblyAttributes.Retargetable);
		}

		/// <summary>
		/// Gets/sets the content type
		/// </summary>
		public AssemblyAttributes ContentType {
			get => unchecked((AssemblyAttributes)attributes) & AssemblyAttributes.ContentType_Mask;
			set => ModifyAttributes(~AssemblyAttributes.ContentType_Mask, value & AssemblyAttributes.ContentType_Mask);
		}

		/// <summary>
		/// <c>true</c> if content type is <c>Default</c>
		/// </summary>
		public bool IsContentTypeDefault => (unchecked((AssemblyAttributes)attributes) & AssemblyAttributes.ContentType_Mask) == AssemblyAttributes.ContentType_Default;

		/// <summary>
		/// <c>true</c> if content type is <c>WindowsRuntime</c>
		/// </summary>
		public bool IsContentTypeWindowsRuntime => (unchecked((AssemblyAttributes)attributes) & AssemblyAttributes.ContentType_Mask) == AssemblyAttributes.ContentType_WindowsRuntime;

		/// <summary>
		/// Finds the module that a module reference refers to, like .NET Framework does it: the name of the module
		/// reference is compared (case insensitively) with each module's file name (the file name of
		/// <see cref="ModuleDef.Location"/>, or <see cref="ModuleDef.Name"/> if it has no location), except for the
		/// manifest module, which is found by the name in its metadata (<see cref="ModuleDef.Name"/>) since it has
		/// no <c>File</c> row.
		/// </summary>
		/// <param name="moduleRef">Module reference</param>
		/// <returns>A <see cref="ModuleDef"/> instance or <c>null</c> if it wasn't found.</returns>
		public ModuleDef? FindModule(ModuleRef? moduleRef) {
			if (moduleRef is null)
				return null;
			var name = UTF8String.ToSystemStringOrEmpty(moduleRef.Name);
			var modules = Modules;
			int count = modules.Count;
			for (int i = 0; i < count; i++) {
				var module = modules[i];
				if (module is null)
					continue;
				if (StringComparer.OrdinalIgnoreCase.Equals(module.GetModuleRefName(), name))
					return module;
			}
			return null;
		}

		/// <summary>
		/// Finds the module of a <c>File</c> row. Only the modules after the manifest module are searched since a
		/// <c>File</c> row never refers to the manifest module. If this assembly was read from a file, it's the module
		/// that was read from the <c>File</c> row's file. If there's no such module in <see cref="Modules"/>, the file
		/// name is compared (case insensitively) with each module's file name: the file name of
		/// <see cref="ModuleDef.Location"/>, or <see cref="ModuleDef.Name"/> if it has no location.
		/// </summary>
		/// <param name="file">File</param>
		/// <returns>A <see cref="ModuleDef"/> instance or <c>null</c> if it wasn't found or if the file has no
		/// metadata.</returns>
		public ModuleDef? FindModule(FileDef? file) => file is null ? null : FindModuleOfFile(file);

		/// <summary>
		/// Finds a module in this assembly by the name in its metadata (<see cref="ModuleDef.Name"/>). Use
		/// <see cref="FindModule(ModuleRef)"/> or <see cref="FindModule(FileDef)"/> to find the module of a
		/// module reference or a <c>File</c> row: they have file names, which can differ from the names in the
		/// metadata.
		/// </summary>
		/// <param name="name">Name of module</param>
		/// <returns>A <see cref="ModuleDef"/> instance or <c>null</c> if it wasn't found.</returns>
		public ModuleDef? FindModule(UTF8String? name) {
			var modules = Modules;
			int count = modules.Count;
			for (int i = 0; i < count; i++) {
				var module = modules[i];
				if (module is null)
					continue;
				if (UTF8String.CaseInsensitiveEquals(module.Name, name))
					return module;
			}
			return null;
		}

		/// <summary>
		/// Creates an <see cref="AssemblyDef"/> instance from a file
		/// </summary>
		/// <param name="fileName">File name of an existing .NET assembly</param>
		/// <param name="context">Module context or <c>null</c></param>
		/// <returns>A new <see cref="AssemblyDef"/> instance</returns>
		/// <exception cref="ArgumentNullException">If <paramref name="fileName"/> is <c>null</c></exception>
		/// <exception cref="BadImageFormatException">If it's not a .NET assembly (eg. not a .NET file or only a .NET module)</exception>
		public static AssemblyDef Load(string fileName, ModuleContext? context) =>
			Load(fileName, new ModuleCreationOptions(context));

		/// <summary>
		/// Creates an <see cref="AssemblyDef"/> instance from a file
		/// </summary>
		/// <param name="fileName">File name of an existing .NET assembly</param>
		/// <param name="options">Module creation options or <c>null</c></param>
		/// <returns>A new <see cref="AssemblyDef"/> instance</returns>
		/// <exception cref="ArgumentNullException">If <paramref name="fileName"/> is <c>null</c></exception>
		/// <exception cref="BadImageFormatException">If it's not a .NET assembly (eg. not a .NET file or only a .NET module)</exception>
		public static AssemblyDef Load(string fileName, ModuleCreationOptions? options = null) {
			if (fileName is null)
				throw new ArgumentNullException(nameof(fileName));
			ModuleDef? module = null;
			try {
				module = ModuleDefMD.Load(fileName, options);
				var asm = module.Assembly
					?? throw new BadImageFormatException($"{fileName} is only a .NET module, not a .NET assembly. Use ModuleDef.Load().");
				return asm;
			}
			catch {
				module?.Dispose();
				throw;
			}
		}

		/// <summary>
		/// Creates an <see cref="AssemblyDef"/> instance from a byte[]
		/// </summary>
		/// <param name="data">Contents of a .NET assembly</param>
		/// <param name="context">Module context or <c>null</c></param>
		/// <returns>A new <see cref="AssemblyDef"/> instance</returns>
		/// <exception cref="ArgumentNullException">If <paramref name="data"/> is <c>null</c></exception>
		/// <exception cref="BadImageFormatException">If it's not a .NET assembly (eg. not a .NET file or only a .NET module)</exception>
		public static AssemblyDef Load(byte[] data, ModuleContext? context) =>
			Load(data, new ModuleCreationOptions(context));

		/// <summary>
		/// Creates an <see cref="AssemblyDef"/> instance from a byte[]
		/// </summary>
		/// <param name="data">Contents of a .NET assembly</param>
		/// <param name="options">Module creation options or <c>null</c></param>
		/// <returns>A new <see cref="AssemblyDef"/> instance</returns>
		/// <exception cref="ArgumentNullException">If <paramref name="data"/> is <c>null</c></exception>
		/// <exception cref="BadImageFormatException">If it's not a .NET assembly (eg. not a .NET file or only a .NET module)</exception>
		public static AssemblyDef Load(byte[] data, ModuleCreationOptions? options = null) {
			if (data is null)
				throw new ArgumentNullException(nameof(data));
			ModuleDef? module = null;
			try {
				module = ModuleDefMD.Load(data, options);
				var asm = module.Assembly
					?? throw new BadImageFormatException($"{module} is only a .NET module, not a .NET assembly. Use ModuleDef.Load().");
				return asm;
			}
			catch {
				module?.Dispose();
				throw;
			}
		}

		/// <summary>
		/// Creates an <see cref="AssemblyDef"/> instance from a memory location
		/// </summary>
		/// <remarks>This is unsafe: the memory is read with a pointer. If dnlib reads memory that isn't mapped, that's an access
		/// violation, which can't be caught: it terminates the process. This can happen if
		/// <list type="bullet">
		/// <item><description>the image layout is guessed and the guess is wrong. Use a <see cref="ModuleDefMD"/> method with an <see cref="PE.ImageLayout"/> parameter if you know it.</description></item>
		/// <item><description>the PE headers or the metadata are invalid, eg. they were changed or erased after the image was loaded</description></item>
		/// <item><description>the memory is unmapped or freed before the module is disposed: the module is read lazily</description></item>
		/// </list>
		/// If you know the size of the memory, use a <see cref="PE.PEImage"/> constructor with a length instead, or copy the memory to a
		/// byte array.</remarks>
		/// <param name="addr">Address of a .NET assembly</param>
		/// <param name="context">Module context or <c>null</c></param>
		/// <returns>A new <see cref="AssemblyDef"/> instance</returns>
		/// <exception cref="ArgumentNullException">If <paramref name="addr"/> is <c>null</c></exception>
		/// <exception cref="BadImageFormatException">If it's not a .NET assembly (eg. not a .NET file or only a .NET module)</exception>
		public static unsafe AssemblyDef LoadUnsafe(IntPtr addr, ModuleContext? context) =>
			LoadUnsafe(addr, new ModuleCreationOptions(context));

		/// <summary>
		/// Creates an <see cref="AssemblyDef"/> instance from a memory location
		/// </summary>
		/// <param name="addr">Address of a .NET assembly</param>
		/// <param name="context">Module context or <c>null</c></param>
		/// <returns>A new <see cref="AssemblyDef"/> instance</returns>
		/// <exception cref="ArgumentNullException">If <paramref name="addr"/> is <c>null</c></exception>
		/// <exception cref="BadImageFormatException">If it's not a .NET assembly (eg. not a .NET file or only a .NET module)</exception>
		[Obsolete(ModuleDefMD.LoadAddressObsoleteMessage)]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public static AssemblyDef Load(IntPtr addr, ModuleContext? context) => LoadUnsafe(addr, context);

		/// <summary>
		/// Creates an <see cref="AssemblyDef"/> instance from a memory location
		/// </summary>
		/// <remarks>This is unsafe: the memory is read with a pointer. If dnlib reads memory that isn't mapped, that's an access
		/// violation, which can't be caught: it terminates the process. This can happen if
		/// <list type="bullet">
		/// <item><description>the image layout is guessed and the guess is wrong. Use a <see cref="ModuleDefMD"/> method with an <see cref="PE.ImageLayout"/> parameter if you know it.</description></item>
		/// <item><description>the PE headers or the metadata are invalid, eg. they were changed or erased after the image was loaded</description></item>
		/// <item><description>the memory is unmapped or freed before the module is disposed: the module is read lazily</description></item>
		/// </list>
		/// If you know the size of the memory, use a <see cref="PE.PEImage"/> constructor with a length instead, or copy the memory to a
		/// byte array.</remarks>
		/// <param name="addr">Address of a .NET assembly</param>
		/// <param name="options">Module creation options or <c>null</c></param>
		/// <returns>A new <see cref="AssemblyDef"/> instance</returns>
		/// <exception cref="ArgumentNullException">If <paramref name="addr"/> is <c>null</c></exception>
		/// <exception cref="BadImageFormatException">If it's not a .NET assembly (eg. not a .NET file or only a .NET module)</exception>
		public static unsafe AssemblyDef LoadUnsafe(IntPtr addr, ModuleCreationOptions? options = null) {
			if (addr == IntPtr.Zero)
				throw new ArgumentNullException(nameof(addr));
			ModuleDef? module = null;
			try {
				module = ModuleDefMD.LoadUnsafe(addr, options);
				var asm = module.Assembly
					?? throw new BadImageFormatException($"{module} (addr: {addr.ToInt64():X8}) is only a .NET module, not a .NET assembly. Use ModuleDefMD.LoadUnsafe().");
				return asm;
			}
			catch {
				module?.Dispose();
				throw;
			}
		}

		/// <summary>
		/// Creates an <see cref="AssemblyDef"/> instance from a memory location
		/// </summary>
		/// <param name="addr">Address of a .NET assembly</param>
		/// <param name="options">Module creation options or <c>null</c></param>
		/// <returns>A new <see cref="AssemblyDef"/> instance</returns>
		/// <exception cref="ArgumentNullException">If <paramref name="addr"/> is <c>null</c></exception>
		/// <exception cref="BadImageFormatException">If it's not a .NET assembly (eg. not a .NET file or only a .NET module)</exception>
		[Obsolete(ModuleDefMD.LoadAddressObsoleteMessage)]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public static AssemblyDef Load(IntPtr addr, ModuleCreationOptions? options = null) => LoadUnsafe(addr, options);

		/// <summary>
		/// Creates an <see cref="AssemblyDef"/> instance from a stream
		/// </summary>
		/// <remarks>This will read all bytes from the stream and call <see cref="Load(byte[],ModuleContext)"/>.
		/// It's better to use one of the other Load() methods.</remarks>
		/// <param name="stream">The stream</param>
		/// <param name="context">Module context or <c>null</c></param>
		/// <returns>A new <see cref="AssemblyDef"/> instance</returns>
		/// <exception cref="ArgumentNullException">If <paramref name="stream"/> is <c>null</c></exception>
		/// <exception cref="BadImageFormatException">If it's not a .NET assembly (eg. not a .NET file or only a .NET module)</exception>
		public static AssemblyDef Load(Stream stream, ModuleContext? context) =>
			Load(stream, new ModuleCreationOptions(context));

		/// <summary>
		/// Creates an <see cref="AssemblyDef"/> instance from a stream
		/// </summary>
		/// <remarks>This will read all bytes from the stream and call <see cref="Load(byte[],ModuleContext)"/>.
		/// It's better to use one of the other Load() methods.</remarks>
		/// <param name="stream">The stream</param>
		/// <param name="options">Module creation options or <c>null</c></param>
		/// <returns>A new <see cref="AssemblyDef"/> instance</returns>
		/// <exception cref="ArgumentNullException">If <paramref name="stream"/> is <c>null</c></exception>
		/// <exception cref="BadImageFormatException">If it's not a .NET assembly (eg. not a .NET file or only a .NET module)</exception>
		public static AssemblyDef Load(Stream stream, ModuleCreationOptions? options = null) {
			if (stream is null)
				throw new ArgumentNullException(nameof(stream));
			ModuleDef? module = null;
			try {
				module = ModuleDefMD.Load(stream, options);
				var asm = module.Assembly
					?? throw new BadImageFormatException($"{module} is only a .NET module, not a .NET assembly. Use ModuleDef.Load().");
				return asm;
			}
			catch {
				module?.Dispose();
				throw;
			}
		}

		/// <summary>
		/// Gets the assembly name with the public key
		/// </summary>
		public string GetFullNameWithPublicKey() => FullNameFactory.AssemblyFullName(this, false);

		/// <summary>
		/// Gets the assembly name with the public key token
		/// </summary>
		public string GetFullNameWithPublicKeyToken() => FullNameFactory.AssemblyFullName(this, true);

		/// <summary>
		/// Finds a <see cref="TypeDef"/>. For speed, enable <see cref="ModuleDef.EnableTypeDefFindCache"/>
		/// if possible (read the documentation first).
		/// </summary>
		/// <param name="fullName">Full name of the type (no assembly information)</param>
		/// <param name="isReflectionName"><c>true</c> if it's a reflection name, and nested
		/// type names are separated by a <c>+</c> character. If <c>false</c>, nested type names
		/// are separated by a <c>/</c> character.</param>
		/// <returns>An existing <see cref="TypeDef"/> or <c>null</c> if it wasn't found.</returns>
		public TypeDef? Find(string fullName, bool isReflectionName) {
			var modules = Modules;
			int count = modules.Count;
			for (int i = 0; i < count; i++) {
				var module = modules[i];
				if (module is null)
					continue;
				// The CLR finds a row of the manifest's ExportedType table before a type of the manifest module (see
				// TryFindExportedTypeInFile())
				if (i == 0 && TryFindExportedTypeInFile(module, fullName, isReflectionName, out var exportedType))
					return exportedType;
				var type = module.Find(fullName, isReflectionName);
				if (type is not null)
					return type;
			}
			return null;
		}

		/// <summary>
		/// Finds a <see cref="TypeDef"/>. Its scope (i.e., module or assembly) is ignored when
		/// looking up the type. For speed, enable <see cref="ModuleDef.EnableTypeDefFindCache"/>
		/// if possible (read the documentation first). A module's global type and the types nested in it
		/// aren't found (see <see cref="ModuleDef.Find(TypeRef)"/>).
		/// </summary>
		/// <param name="typeRef">The type ref</param>
		/// <returns>An existing <see cref="TypeDef"/> or <c>null</c> if it wasn't found.</returns>
		public TypeDef? Find(TypeRef? typeRef) => Find(typeRef, false, out _);

		// forwarder is the manifest's ExportedType row of a type in another assembly that has the type's name: this
		// assembly doesn't have the type. canReferenceGlobalType: see Resolver.TypeRefCanReferenceGlobalType
		internal TypeDef? Find(TypeRef? typeRef, bool canReferenceGlobalType, out ExportedType? forwarder) {
			forwarder = null;
			var modules = Modules;
			int count = modules.Count;
			for (int i = 0; i < count; i++) {
				var module = modules[i];
				if (module is null)
					continue;
				// The CLR finds a row of the manifest's ExportedType table before a type of the manifest module (see
				// TryFindExportedTypeInFile())
				if (i == 0 && typeRef is not null && module.HasExportedTypes && TryFindExportedTypeInFile(module, typeRef, canReferenceGlobalType, out var exportedType, out forwarder))
					return exportedType;
				var type = module.Find(typeRef, canReferenceGlobalType);
				if (type is not null)
					return type;
			}
			return null;
		}

		// The CLR finds a type of another module of the assembly through the ExportedType table of the manifest
		// module. If the row has the token of the type in that module (TypeDefId), the CLR uses the type with that
		// token and doesn't check its name; a token that doesn't exist is no type. Without a token the type is
		// found by its name in that module. Only if no row has the name, the types of the modules are searched (the
		// caller does that): the CLR's type hash table (clsload.cpp PopulateAvailableClassHashTable()) has the
		// manifest module's types first and then the ExportedType rows, and a lookup returns the newest entry. A row
		// of a type in another assembly (a type forwarder) with the name means that this assembly doesn't have the
		// type, also if the manifest module has a type with that name.
		// Returns true if a row with the name was found, type is then the type or null.
		bool TryFindExportedTypeInFile(ModuleDef? manifestModule, string fullName, bool isReflectionName, out TypeDef? type) =>
			TryFindExportedTypeInFile(manifestModule, null, true, a => MayHaveFullName(a, fullName, isReflectionName) && (isReflectionName ? a.ReflectionFullName : a.FullName) == fullName,
				module => module.Find(fullName, isReflectionName), out type, out _);

		// A full name ends with the type's name. Checked first so that the full name of every row isn't created (it's
		// called for every type that is found). The reflection name of a name with these chars is escaped.
		static bool MayHaveFullName(ExportedType exportedType, string fullName, bool isReflectionName) {
			var name = exportedType.TypeName?.String;
			if (name is null)
				return true;
			if (isReflectionName && name.IndexOfAny(reflectionEscapedChars) >= 0)
				return true;
			return fullName.EndsWith(name, StringComparison.Ordinal);
		}
		static readonly char[] reflectionEscapedChars = [',', '+', '&', '*', '[', ']', '\\'];

		// Compares names, without creating the full names (it's called for every type that is resolved)
		bool TryFindExportedTypeInFile(ModuleDef manifestModule, TypeRef typeRef, bool canReferenceGlobalType, out TypeDef? type, out ExportedType? forwarder) =>
			TryFindExportedTypeInFile(manifestModule, ExportedType.GetRowName(typeRef), canReferenceGlobalType, a => new SigComparer(SigComparerOptions.DontCompareTypeScope).Equals(a, typeRef),
				module => module.Find(typeRef, canReferenceGlobalType), out type, out forwarder);

		// name: the name of the row (see ExportedType.GetRowName()), or null to check all rows
		// canReferenceGlobalType: the global type or a type nested in it can be found (a search by name finds them)
		bool TryFindExportedTypeInFile(ModuleDef? manifestModule, UTF8String? name, bool canReferenceGlobalType, Func<ExportedType, bool> hasTheName, Func<ModuleDef, TypeDef?> findType, out TypeDef? type, out ExportedType? forwarder) {
			type = null;
			forwarder = null;
			if (manifestModule is null)
				return false;
			// If more than one row has the name, .NET uses the last one (its type hash table returns the newest entry). It
			// has only forwarders. .NET Framework uses the first one of a type in another file of the assembly.
			ExportedType? firstInFile = null;
			var exportedTypes = manifestModule.ExportedTypes;
			int index = exportedTypes.Count;
			while (ExportedType.FindPreviousRow(exportedTypes, ref index, name) is ExportedType exportedType) {
				var implementation = GetImplementation(exportedType);
				// A row without a file or an assembly is ignored
				if (implementation is not FileDef and not AssemblyRef)
					continue;
				if (!hasTheName(exportedType))
					continue;
				// The type is in another assembly: it's not a type of this assembly, also if a module has a
				// type with that name
				if (implementation is not FileDef) {
					if (firstInFile is not null)
						continue;
					forwarder = exportedType;
					return true;
				}
				firstInFile = exportedType;
				// Mono always uses the last one
				if (manifestModule is ModuleDefMD { IsReadLikeMono: true })
					break;
			}
			if (firstInFile is null)
				return false;
			type = FindTypeInFile(firstInFile, (FileDef)GetImplementation(firstInFile)!, canReferenceGlobalType, findType);
			return true;
		}

		// false if the file's module isn't loaded, eg. because the assembly was loaded from memory
		internal bool IsModuleOfFileLoaded(FileDef file) => FindModuleOfFile(file) is not null;

		// Finds the type of a row that says that it's in another file of this assembly, see TryFindExportedTypeInFile()
		internal TypeDef? FindTypeInFile(ExportedType exportedType, FileDef file, TypeRef typeRef, bool canReferenceGlobalType) =>
			FindTypeInFile(exportedType, file, canReferenceGlobalType, module => module.Find(typeRef, canReferenceGlobalType));

		TypeDef? FindTypeInFile(ExportedType exportedType, FileDef file, bool canReferenceGlobalType, Func<ModuleDef, TypeDef?> findType) {
			var module = FindModuleOfFile(file);
			if (module is null)
				return null;
			uint typeDefId = exportedType.TypeDefId;
			if (typeDefId == 0 || module is not ModuleDefMD moduleMD)
				return findType(module);
			if (MDToken.ToTable(typeDefId) != Table.TypeDef)
				return null;
			var type = moduleMD.ResolveTypeDef(MDToken.ToRID(typeDefId));
			// Like a search by name: the global type and the types nested in it are found only if it's allowed
			if (type is not null && !canReferenceGlobalType && IsInGlobalType(type))
				return null;
			return type;
		}

		// true if it's the global type or a type nested in it
		internal static bool IsInGlobalType(TypeDef type) {
			for (int i = 0; i < 100 && type.DeclaringType is TypeDef declaringType; i++)
				type = declaringType;
			return type.IsGlobalModuleType;
		}

		// Where the type is, or the type that it's nested in: a file or an assembly
		internal static IImplementation? GetImplementation(ExportedType exportedType) {
			var implementation = exportedType.Implementation;
			for (int i = 0; i < 100 && implementation is ExportedType declaringType; i++)
				implementation = declaringType.Implementation;
			return implementation;
		}

		// The module (not the manifest module) that was loaded from the file
		private protected virtual ModuleDef? FindModuleOfFile(FileDef file) {
			if (!file.ContainsMetadata)
				return null;
			var modules = Modules;
			int count = modules.Count;
			string fileName = UTF8String.ToSystemStringOrEmpty(file.Name);
			for (int i = 1; i < count; i++) {
				var module = modules[i];
				if (module is null)
					continue;
				if (StringComparer.OrdinalIgnoreCase.Equals(module.GetFileName(), fileName))
					return module;
			}
			return null;
		}

		/// <summary>
		/// Writes the assembly to a file on disk. If the file exists, it will be truncated.
		/// </summary>
		/// <param name="filename">Filename</param>
		/// <param name="options">Writer options</param>
		/// <exception cref="InvalidOperationException">The assembly has no modules</exception>
		public void Write(string filename, ModuleWriterOptions? options = null) =>
			GetManifestModuleForWrite().Write(filename, options);

		/// <summary>
		/// Writes the assembly to a stream.
		/// </summary>
		/// <param name="dest">Destination stream</param>
		/// <param name="options">Writer options</param>
		/// <exception cref="InvalidOperationException">The assembly has no modules</exception>
		public void Write(Stream dest, ModuleWriterOptions? options = null) =>
			GetManifestModuleForWrite().Write(dest, options);

		// The first string of a custom attribute blob after its prolog, or null if the prolog isn't 0x0001 or the string is
		// null or invalid (the CLR throws then)
		static string? ReadFirstString(byte[] blob) {
			var reader = ByteArrayDataReaderFactory.CreateReader(blob);
			if (reader.Length < 3 || reader.ReadUInt16() != 1)
				return null;
			if (reader.ReadByte() == 0xFF)
				return null;
			reader.Position--;
			if (!reader.TryReadCompressedUInt32(out uint length) || length > reader.BytesLeft)
				return null;
			return reader.ReadUtf8String((int)length);
		}

		/// <summary>
		/// Checks whether this assembly is a friend assembly of <paramref name="targetAsm"/>, like CoreCLR does it:
		/// <paramref name="targetAsm"/> has an <c>InternalsVisibleToAttribute</c> with this assembly's name. Names
		/// are compared case-insensitively. A name without a public key matches a signed or unsigned assembly,
		/// even if <paramref name="targetAsm"/> is signed (C# doesn't compile that, but the CLR allows it). A name
		/// with a public key only matches an assembly with that key. If any of the attributes, or any
		/// <c>IgnoresAccessChecksToAttribute</c> of <paramref name="targetAsm"/>, has an invalid name
		/// (eg. it can't be parsed, or it has a version, a culture or a public key token), the CLR throws and no
		/// assembly is a friend.
		/// <para>
		/// .NET Framework differs: if <paramref name="targetAsm"/> is signed, names without a public key are
		/// ignored, and a processor architecture or <c>Retargetable=Yes</c> in a name is an error.
		/// </para>
		/// </summary>
		/// <param name="targetAsm">Target assembly</param>
		public bool IsFriendAssemblyOf([NotNullWhen(true)] AssemblyDef? targetAsm) {
			if (targetAsm is null)
				return false;
			if (this == targetAsm)
				return true;

			return CheckFriendNames(targetAsm, "System.Runtime.CompilerServices.InternalsVisibleToAttribute", out bool isFriend) &&
				// These names aren't friends, but the CLR reads both attributes at the same time and throws if any name is invalid
				CheckFriendNames(targetAsm, "System.Runtime.CompilerServices.IgnoresAccessChecksToAttribute", out _) &&
				isFriend;
		}

		// Returns false if a name is null or invalid: the CLR throws then, and no assembly is a friend
		bool CheckFriendNames(AssemblyDef targetAsm, string attributeName, out bool isMatch) {
			isMatch = false;
			foreach (var ca in targetAsm.CustomAttributes.FindAll(attributeName)) {
				string? asmName;
				if (ca.IsRawBlob) {
					// The CLR only checks the prolog and reads the first string (FriendAssemblyDescriptor::
					// CreateFriendAssemblyDescriptor()), it doesn't check the constructor or the rest of the blob: a blob
					// that dnlib couldn't parse still names a friend assembly
					asmName = ReadFirstString(ca.RawData);
				}
				else {
					if (ca.ConstructorArguments.Count == 0)
						continue;
					var arg = ca.ConstructorArguments[0];
					if (arg.Type.GetElementType() != ElementType.String)
						continue;
					asmName = UTF8String.ToSystemString(arg.Value as UTF8String);
				}
				if (asmName is null || !FriendAssemblyName.TryParse(asmName, out var friendName))
					return false;
				// Keep going after a match: a later invalid name still makes the CLR throw
				if (!isMatch && friendName.Matches(this))
					isMatch = true;
			}

			return true;
		}

		/// <summary>
		/// Obsolete, use <see cref="CreateAssemblySignatureKeyAttribute(StrongNamePublicKey, StrongNameKey, StrongNamePublicKey)"/>:
		/// an existing attribute is never updated.
		/// </summary>
		/// <param name="identityPubKey">Identity public key</param>
		/// <param name="identityKey">Identity strong name key pair</param>
		/// <param name="signaturePubKey">Signature public key</param>
		[Obsolete("Use " + nameof(CreateAssemblySignatureKeyAttribute) + "() instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public void UpdateOrCreateAssemblySignatureKeyAttribute(StrongNamePublicKey identityPubKey, StrongNameKey identityKey, StrongNamePublicKey signaturePubKey) =>
			CreateAssemblySignatureKeyAttribute(identityPubKey, identityKey, signaturePubKey);

		/// <summary>
		/// Replaces all <c>System.Reflection.AssemblySignatureKeyAttribute</c> attributes with a new one. This
		/// attribute is used in enhanced strong naming with key migration.
		/// See http://msdn.microsoft.com/en-us/library/hh415055.aspx
		/// </summary>
		/// <param name="identityPubKey">Identity public key</param>
		/// <param name="identityKey">Identity strong name key pair</param>
		/// <param name="signaturePubKey">Signature public key</param>
		public void CreateAssemblySignatureKeyAttribute(StrongNamePublicKey identityPubKey, StrongNameKey identityKey, StrongNamePublicKey signaturePubKey) {
			var manifestModule = ManifestModule;
			if (manifestModule is null)
				return;

			// Remove all existing attributes, then add a new one
			for (int i = 0; i < CustomAttributes.Count; i++) {
				if (CustomAttributes[i].TypeFullName != "System.Reflection.AssemblySignatureKeyAttribute")
					continue;
				CustomAttributes.RemoveAt(i);
				i--;
			}

			var ca = NewAssemblySignatureKeyAttribute(manifestModule);

			var counterSig = StrongNameKey.CreateCounterSignatureAsString(identityPubKey, identityKey, signaturePubKey);
			ca.ConstructorArguments[0] = new CAArgument(manifestModule.CorLibTypes.String, new UTF8String(signaturePubKey.ToString()));
			ca.ConstructorArguments[1] = new CAArgument(manifestModule.CorLibTypes.String, new UTF8String(counterSig));
			CustomAttributes.Add(ca);
		}

		ModuleDef GetManifestModuleForWrite() =>
			ManifestModule ?? throw new InvalidOperationException("Can't write the assembly: it has no modules");

		static CustomAttribute NewAssemblySignatureKeyAttribute(ModuleDef manifestModule) {
			var owner = manifestModule.UpdateRowId(new TypeRefUser(manifestModule, "System.Reflection", "AssemblySignatureKeyAttribute", manifestModule.CorLibTypes.AssemblyRef));
			var methodSig = MethodSig.CreateInstance(manifestModule.CorLibTypes.Void, manifestModule.CorLibTypes.String, manifestModule.CorLibTypes.String);
			var ctor = manifestModule.UpdateRowId(new MemberRefUser(manifestModule, MethodDef.InstanceConstructorName, methodSig, owner));
			var ca = new CustomAttribute(ctor);
			ca.ConstructorArguments.Add(new CAArgument(manifestModule.CorLibTypes.String, UTF8String.Empty));
			ca.ConstructorArguments.Add(new CAArgument(manifestModule.CorLibTypes.String, UTF8String.Empty));
			return ca;
		}

		/// <summary>
		/// Gets the original <c>System.Runtime.Versioning.TargetFrameworkAttribute</c> custom attribute information if possible.
		/// It reads this from the original metadata and doesn't use <see cref="CustomAttributes"/>.
		/// Returns false if the custom attribute isn't present or if it is invalid.
		/// </summary>
		/// <param name="framework">Framework name</param>
		/// <param name="version">Version</param>
		/// <param name="profile">Profile</param>
		/// <returns></returns>
		public virtual bool TryGetOriginalTargetFrameworkAttribute([NotNullWhen(true)] out string? framework, [NotNullWhen(true)] out Version? version, out string? profile) {
			framework = null;
			version = null;
			profile = null;
			return false;
		}

		/// <inheritdoc/>
		void IListListener<ModuleDef>.OnLazyAdd(int index, ref ModuleDef module) {
			if (module is null)
				return;
#if DEBUG
			if (module.Assembly is null)
				throw new InvalidOperationException("Module.Assembly is null");
#endif
		}

		/// <inheritdoc/>
		void IListListener<ModuleDef>.OnAdd(int index, ModuleDef module) {
			if (module is null)
				return;
			if (module.Assembly is not null)
				throw new InvalidOperationException("Module already has an assembly. Remove it from that assembly before adding it to this assembly.");
			module.Assembly = this;
		}

		/// <inheritdoc/>
		void IListListener<ModuleDef>.OnRemove(int index, ModuleDef module) => module?.Assembly = null;

		/// <inheritdoc/>
		void IListListener<ModuleDef>.OnResize(int index) {
		}

		/// <inheritdoc/>
		void IListListener<ModuleDef>.OnClear() {
			foreach (var module in modules!.GetEnumerable_NoLock()) {
				module?.Assembly = null;
			}
		}

		/// <inheritdoc/>
		public override string ToString() => FullName;
	}

	/// <summary>
	/// An Assembly row created by the user and not present in the original .NET file
	/// </summary>
	public class AssemblyDefUser : AssemblyDef {
		/// <summary>
		/// Default constructor
		/// </summary>
		public AssemblyDefUser()
			: this(UTF8String.Empty, new Version(0, 0, 0, 0)) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Simple name</param>
		/// <exception cref="ArgumentNullException">If any of the args is invalid</exception>
		public AssemblyDefUser(UTF8String name)
			: this(name, new Version(0, 0, 0, 0), new PublicKey()) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Simple name</param>
		/// <param name="version">Version</param>
		/// <exception cref="ArgumentNullException">If any of the args is invalid</exception>
		public AssemblyDefUser(UTF8String name, Version version)
			: this(name, version, new PublicKey()) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Simple name</param>
		/// <param name="version">Version</param>
		/// <param name="publicKey">Public key</param>
		/// <exception cref="ArgumentNullException">If any of the args is invalid</exception>
		public AssemblyDefUser(UTF8String name, Version version, PublicKey? publicKey)
			: this(name, version, publicKey, UTF8String.Empty) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Simple name</param>
		/// <param name="version">Version</param>
		/// <param name="publicKey">Public key</param>
		/// <param name="locale">Locale</param>
		/// <exception cref="ArgumentNullException">If any of the args is invalid</exception>
		public AssemblyDefUser(UTF8String name, Version version, PublicKey? publicKey, UTF8String locale) {
			if (name is null)
				throw new ArgumentNullException(nameof(name));
			if (locale is null)
				throw new ArgumentNullException(nameof(locale));
			modules = new(this);
			this.name = UTF8String.EmptyIfNull(name);
			this.version = version ?? throw new ArgumentNullException(nameof(version));
			this.publicKey = publicKey ?? new PublicKey();
			culture = UTF8String.EmptyIfNull(locale);
			attributes = (int)AssemblyAttributes.None;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="asmName">Assembly name info</param>
		/// <exception cref="ArgumentNullException">If <paramref name="asmName"/> is <c>null</c></exception>
		public AssemblyDefUser(AssemblyName asmName)
			: this(new AssemblyNameInfo(asmName)) {
#pragma warning disable SYSLIB0037 // Obsolete, but CoreCLR still returns the assembly's hash algorithm
			hashAlgorithm = unchecked((AssemblyHashAlgorithm)asmName.HashAlgorithm);
#pragma warning restore SYSLIB0037
			attributes = unchecked((int)AssemblyNameInfo.GetAttributes(asmName));
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="asmName">Assembly name info. If it has no version, the assembly has the version
		/// 65535.65535.65535.65535 too ("no version").</param>
		/// <exception cref="ArgumentNullException">If <paramref name="asmName"/> is <c>null</c></exception>
		public AssemblyDefUser(IAssembly asmName) {
			if (asmName is null)
				throw new ArgumentNullException(nameof(asmName));
			modules = new(this);
			name = UTF8String.EmptyIfNull(asmName.Name);
			version = asmName.Version;
			publicKey = asmName.PublicKeyOrToken as PublicKey ?? new PublicKey();
			culture = UTF8String.EmptyIfNull(asmName.Culture);
			attributes = (int)asmName.ContentType;
			hashAlgorithm = AssemblyHashAlgorithm.SHA1;
		}
	}

	/// <summary>
	/// Created from a row in the Assembly table
	/// </summary>
	sealed class AssemblyDefMD : AssemblyDef, IMDTokenProviderMD {
		/// <summary>The module where this instance is located</summary>
		readonly ModuleDefMD readerModule;

		/// <inheritdoc/>
		public uint OrigRid { get; }

		/// <inheritdoc/>
		protected override void InitializeDeclSecurities() {
			var list = readerModule.Metadata.GetDeclSecurityRidList(Table.Assembly, OrigRid);
			var tmp = readerModule.CreateDeclSecurityList(list, null);
			Interlocked.CompareExchange(ref declSecurities, tmp, null);
		}

		/// <summary>
		/// The name (and version, public key, etc) the assembly had when it was loaded
		/// </summary>
		internal AssemblyDef OriginalAssembly {
			get {
				if (originalAssembly is null) {
					bool b = readerModule.TablesStream.TryReadAssemblyRow(OrigRid, out var row);
					Debug2.Assert(b);
					Interlocked.CompareExchange(ref originalAssembly, new AssemblyDefUser(readerModule.StringsStream.ReadNoNull(row.Name),
						new Version(row.MajorVersion, row.MinorVersion, row.BuildNumber, row.RevisionNumber),
						new PublicKey(readerModule.BlobStream.Read(row.PublicKey)), readerModule.StringsStream.ReadNoNull(row.Locale)) {
						Attributes = unchecked((AssemblyAttributes)row.Flags),
					}, null);
				}
				return originalAssembly;
			}
		}
		AssemblyDef? originalAssembly;

		// The module that was read from the file of every row in readerModule.GetModuleRidList(), or null if it hasn't
		// been read yet. Modules can't be used to find it: the user can add, remove and move modules. Modules keeps them
		// alive, so if there's no target, the module was removed.
		WeakReference?[]? modulesOfFiles;

		private protected override ModuleDef? FindModuleOfFile(FileDef file) {
			if (!file.ContainsMetadata)
				return null;
			var list = readerModule.GetModuleRidList();
			for (int i = 0; i < list.Count; i++) {
				if (list[i] != file.Rid || readerModule.ResolveFile(file.Rid) != file)
					continue;
				var module = GetModuleOfFile(i);
				// If it was removed, another module could have replaced it: it's found by its file name
				if (module?.Assembly == this)
					return module;
				break;
			}
			return base.FindModuleOfFile(file);
		}

		ModuleDef? GetModuleOfFile(int index) {
			var modules = Modules;
			// Reading the element of the list reads the module. It's at this index if the list hasn't been changed.
			if (modulesOfFiles![index] is null && index + 1 < modules.Count)
				_ = modules[index + 1];
			// A module that was inserted moves the elements that haven't been read yet
			for (int i = 0; modulesOfFiles[index] is null && i < modules.Count; i++)
				_ = modules[i];
			return modulesOfFiles[index]?.Target as ModuleDef;
		}

		/// <summary>
		/// <c>true</c> if the module of the file is still in <see cref="AssemblyDef.Modules"/> and still has one of its types.
		/// If all types were moved or removed, the module was merged into another one and its file isn't needed anymore: the
		/// runtime would throw if it doesn't exist. No module is read: one that hasn't been read wasn't changed.
		/// </summary>
		/// <param name="module">The module with the <c>File</c> row</param>
		/// <param name="fileRid">Rid of a <c>File</c> row of a .NET module</param>
		internal bool HasModuleOfFile(ModuleDefMD module, uint fileRid) {
			if (module != readerModule)
				return false;
			var list = readerModule.GetModuleRidList();
			for (int i = 0; i < list.Count; i++) {
				if (list[i] != fileRid)
					continue;
				if (modulesOfFiles?[i] is not WeakReference weakRef)
					return true;
				return weakRef.Target is ModuleDef fileModule && fileModule.Assembly == this && !HasLostAllTypes(fileModule);
			}
			return true;
		}

		/// <summary>
		/// <c>true</c> if a file with metadata wasn't found when the assembly was loaded, eg. because it was loaded from memory.
		/// A module that was removed from <see cref="AssemblyDef.Modules"/> isn't missing. It's also <c>true</c> if the
		/// manifest module was disposed: a type that hasn't been read yet can't be found.
		/// </summary>
		internal bool HasMissingModule {
			get {
				if (readerModule.IsDisposed)
					return true;
				if (readerModule.TablesStream.FileTable.Rows == 0)
					return false;
				if (hasMissingModule == 0)
					hasMissingModule = GetHasMissingModule() ? 1 : 2;
				return hasMissingModule == 1;
			}
		}
		// It never changes: 0 = not known, 1 = true, 2 = false. It's checked for every reference to the assembly itself, and the
		// File table can be big.
		volatile int hasMissingModule;

		bool GetHasMissingModule() {
			uint rows = readerModule.TablesStream.FileTable.Rows;
			// The rids are sorted
			var list = readerModule.GetModuleRidList();
			int index = 0;
			for (uint rid = 1; rid <= rows; rid++) {
				if (index < list.Count && list[index] == rid)
					index++;
				else if (readerModule.TablesStream.TryReadFileRow(rid, out var row) && ((FileAttributes)row.Flags & FileAttributes.ContainsNoMetadata) == 0)
					return true;
			}
			return false;
		}

		static bool HasLostAllTypes(ModuleDef module) {
			// The global type isn't moved. A module that never had another type is kept.
			if (module is not ModuleDefMD moduleMD || moduleMD.Metadata.GetNonNestedClassRidList().Count <= 1)
				return false;
			var types = module.Types;
			for (int i = 0; i < types.Count; i++) {
				if (types[i] is TypeDefMD type && type.ReaderModule == module && type.OrigRid != 1)
					return false;
			}
			return true;
		}

		/// <inheritdoc/>
		protected override void InitializeModules() {
			var list = readerModule.GetModuleRidList();
			// Only the elements of the list that is used are read, so it's the only one that writes to the array
			var newModulesOfFiles = new WeakReference?[list.Count];
			newModulesOfFiles = Interlocked.CompareExchange(ref modulesOfFiles, newModulesOfFiles, null) ?? newModulesOfFiles;
			var tmp = new LazyList<ModuleDef, RidList>(list.Count + 1, this, list, (list2, index) => {
				ModuleDef? module;
				if (index == 0)
					module = readerModule;
				else
					module = readerModule.ReadModule(list2[index - 1], this);
				module ??= new ModuleDefUser("INVALID", Guid.NewGuid());
				module.Assembly = this;
				if (index != 0)
					newModulesOfFiles[index - 1] = new WeakReference(module);
				return module;
			});
			Interlocked.CompareExchange(ref modules, tmp, null);
		}

		/// <inheritdoc/>
		protected override void InitializeCustomAttributes() {
			var tmp = readerModule.CreateCustomAttributeCollection(Table.Assembly, OrigRid);
			Interlocked.CompareExchange(ref customAttributes, tmp, null);
		}

		/// <inheritdoc/>
		protected override void InitializeCustomDebugInfos() {
			var list = new List<PdbCustomDebugInfo>();
			readerModule.InitializeCustomDebugInfos(new MDToken(MDToken.Table, OrigRid), new GenericParamContext(), list);
			Interlocked.CompareExchange(ref customDebugInfos, list, null);
		}

		/// <inheritdoc/>
		public override bool TryGetOriginalTargetFrameworkAttribute([NotNullWhen(true)] out string? framework, [NotNullWhen(true)] out Version? version, out string? profile) {
			if (!hasInitdTFA)
				InitializeTargetFrameworkAttribute();
			framework = tfaFramework;
			version = tfaVersion;
			profile = tfaProfile;
			return tfaReturnValue;
		}
		volatile bool hasInitdTFA;
		string? tfaFramework;
		Version? tfaVersion;
		string? tfaProfile;
		bool tfaReturnValue;

		void InitializeTargetFrameworkAttribute() {
			if (hasInitdTFA)
				return;
			// The assembly resolvers call this method, also if the module with the reference was disposed
			if (readerModule.IsDisposed)
				return;

			var list = readerModule.Metadata.GetCustomAttributeRidList(Table.Assembly, OrigRid);
			var gpContext = new GenericParamContext();
			for (int i = 0; i < list.Count; i++) {
				var caRid = list[i];
				if (!readerModule.TablesStream.TryReadCustomAttributeRow(caRid, out var caRow))
					continue;

				// The name is read first, and only from the rows of a TypeRef or TypeDef. Resolving the constructor of a
				// generic attribute can resolve an AssemblyRef, and a custom AssemblyResolver that calls this method would
				// make it an infinite loop. The TargetFrameworkAttribute is never generic.
				if (!CodedToken.CustomAttributeType.Decode(caRow.Type, out MDToken token) || !TryGetOriginalName(token, out var ns, out var name))
					continue;
				if (ns != nameSystemRuntimeVersioning || name != nameTargetFrameworkAttribute)
					continue;
				var caType = readerModule.ResolveCustomAttributeType(caRow.Type, gpContext);
				// Only TargetFrameworkAttribute(string): the custom attribute reader resolves the types of enum
				// arguments (a constructor argument or a named argument), and the assembly resolver calls this method
				// again (eg. TargetRuntimeDetector) and the stack overflows. The string is read without the reader.
				if (!IsCtorWithOneStringParameter(caType))
					continue;
				var s = ReadFirstStringArgument(caRow.Value);
				if (s is null)
					continue;
				if (TryCreateTargetFrameworkInfo(s, out var tmpFramework, out var tmpVersion, out var tmpProfile)) {
					tfaFramework = tmpFramework;
					tfaVersion = tmpVersion;
					tfaProfile = tmpProfile;
					tfaReturnValue = true;
					break;
				}
			}

			hasInitdTFA = true;
		}
		static bool IsCtorWithOneStringParameter(ICustomAttributeType? caType) {
			var sig = (caType as IMethod)?.MethodSig;
			return sig is not null && sig.HasThis && sig.GenParamCount == 0 && sig.ParamsAfterSentinel is null &&
				sig.Params.Count == 1 && sig.Params[0]?.ElementType == ElementType.String && sig.RetType?.ElementType == ElementType.Void;
		}

		// The custom attribute blob: prolog 0x0001, then the string (a compressed length and UTF-8 bytes, or 0xFF if
		// it's null). The named arguments are ignored.
		string? ReadFirstStringArgument(uint blobOffset) {
			if (!readerModule.BlobStream.TryCreateReader(blobOffset, out var reader))
				return null;
			if (reader.BytesLeft < 3 || reader.ReadUInt16() != 1)
				return null;
			// BytesLeft >= 1
			if (PeekByte(ref reader) == 0xFF)
				return null;
			if (!reader.TryReadCompressedUInt32(out uint length) || length > reader.BytesLeft)
				return null;
			return reader.ReadUtf8String((int)length);
		}

		static byte PeekByte(ref dnlib.IO.DataReader reader) {
			var pos = reader.Position;
			var b = reader.ReadByte();
			reader.Position = pos;
			return b;
		}

		static readonly UTF8String nameSystemRuntimeVersioning = new("System.Runtime.Versioning");
		static readonly UTF8String nameTargetFrameworkAttribute = new("TargetFrameworkAttribute");

		// Gets the name that the constructor's type has in the file, the type could've been renamed since then
		bool TryGetOriginalName(MDToken ctor, [NotNullWhen(true)] out UTF8String? ns, [NotNullWhen(true)] out UTF8String? name) {
			var tablesStream = readerModule.TablesStream;
			MDToken type = default;
			if (ctor.Table == Table.MemberRef) {
				if (tablesStream.TryReadMemberRefRow(ctor.Rid, out var mrRow))
					CodedToken.MemberRefParent.Decode(mrRow.Class, out type);
			}
			else if (ctor.Table == Table.Method)
				type = new MDToken(Table.TypeDef, readerModule.Metadata.GetOwnerTypeOfMethod(ctor.Rid));
			if (type.Table == Table.TypeRef && tablesStream.TryReadTypeRefRow(type.Rid, out var trRow)) {
				ns = readerModule.StringsStream.ReadNoNull(trRow.Namespace);
				name = readerModule.StringsStream.ReadNoNull(trRow.Name);
				return true;
			}
			if (type.Table == Table.TypeDef && tablesStream.TryReadTypeDefRow(type.Rid, out var tdRow)) {
				ns = readerModule.StringsStream.ReadNoNull(tdRow.Namespace);
				name = readerModule.StringsStream.ReadNoNull(tdRow.Name);
				return true;
			}
			ns = null;
			name = null;
			return false;
		}

		internal static bool TryCreateTargetFrameworkInfo(string attrString, [NotNullWhen(true)] out string? framework, [NotNullWhen(true)] out Version? version, out string? profile) {
			framework = null;
			version = null;
			profile = null;

			// See corclr/src/mscorlib/src/System/Runtime/Versioning/BinaryCompatibility.cs
			var values = attrString.Split(',');
			if (values.Length is < 2 or > 3)
				return false;
			var frameworkRes = values[0].Trim();
			if (frameworkRes.Length == 0)
				return false;

			Version? versionRes = null;
			string? profileRes = null;
			for (int i = 1; i < values.Length; i++) {
				var kvp = values[i].Split('=');
				if (kvp.Length != 2)
					return false;

				var key = kvp[0].Trim();
				var value = kvp[1].Trim();

				if (key.Equals("Version", StringComparison.OrdinalIgnoreCase)) {
					if (value.StartsWith("v", StringComparison.OrdinalIgnoreCase))
						value = value.Substring(1);
					if (!TryParse(value, out versionRes))
						return false;
					versionRes = new Version(versionRes.Major, versionRes.Minor, versionRes.Build == -1 ? 0 : versionRes.Build, 0);
				}
				else if (key.Equals("Profile", StringComparison.OrdinalIgnoreCase)) {
					if (!String2.IsNullOrEmpty(value))
						profileRes = value;
				}
			}
			if (versionRes is null)
				return false;

			framework = frameworkRes;
			version = versionRes;
			profile = profileRes;
			return true;
		}

		static int ParseInt32(string s) => int.TryParse(s, out int res) ? res : 0;

		static bool TryParse(string s, [NotNullWhen(true)] out Version? version) {
			Match m;

			// Not \d: it's any Unicode digit, and only 0-9 can be parsed
			m = Regex.Match(s, @"^([0-9]+)\.([0-9]+)$");
			if (m.Groups.Count == 3) {
				version = new Version(ParseInt32(m.Groups[1].Value), ParseInt32(m.Groups[2].Value));
				return true;
			}

			m = Regex.Match(s, @"^([0-9]+)\.([0-9]+)\.([0-9]+)$");
			if (m.Groups.Count == 4) {
				version = new Version(ParseInt32(m.Groups[1].Value), ParseInt32(m.Groups[2].Value), ParseInt32(m.Groups[3].Value));
				return true;
			}

			m = Regex.Match(s, @"^([0-9]+)\.([0-9]+)\.([0-9]+)\.([0-9]+)$");
			if (m.Groups.Count == 5) {
				version = new Version(ParseInt32(m.Groups[1].Value), ParseInt32(m.Groups[2].Value), ParseInt32(m.Groups[3].Value), ParseInt32(m.Groups[4].Value));
				return true;
			}

			version = null;
			return false;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="readerModule">The module which contains this <c>Assembly</c> row</param>
		/// <param name="rid">Row ID</param>
		public AssemblyDefMD(ModuleDefMD readerModule, uint rid) {
			OrigRid = rid;
			this.rid = rid;
			this.readerModule = readerModule;
			if (rid != 1)
				modules = new(this);
			bool b = readerModule.TablesStream.TryReadAssemblyRow(OrigRid, out var row);
			Debug2.Assert(b);
			hashAlgorithm = (AssemblyHashAlgorithm)row.HashAlgId;
			version = new Version(row.MajorVersion, row.MinorVersion, row.BuildNumber, row.RevisionNumber);
			attributes = unchecked((int)row.Flags);
			name = readerModule.StringsStream.ReadNoNull(row.Name);
			culture = readerModule.StringsStream.ReadNoNull(row.Locale);
			publicKey = new PublicKey(readerModule.BlobStream.Read(row.PublicKey));
		}
	}
}
