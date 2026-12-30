// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using dnlib.PE;
using dnlib.Utils;
using dnlib.IO;
using dnlib.DotNet.MD;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;
using dnlib.W32Resources;

using DNW = dnlib.DotNet.Writer;
using dnlib.DotNet.Pdb.Symbols;
using System.Runtime.CompilerServices;

namespace dnlib.DotNet {
	/// <summary>
	/// Created from a row in the Module table
	/// </summary>
	public sealed class ModuleDefMD : ModuleDefMD2, IInstructionOperandResolver, ITokenResolver2 {
		/// <summary>The file that contains all .NET metadata</summary>
		MetadataBase metadata;
		readonly MethodBodyReaderOptions methodBodyReaderOptions;
		// The options of the assembly's other modules (see ReadModule()). It's a copy, the caller can change the options
		// that were passed to Load().
		readonly ModuleCreationOptions otherModuleOptions;

		/// <summary>
		/// <see cref="ModuleCreationOptions.Runtime"/> or <c>null</c> if it wasn't set
		/// </summary>
		internal CLRRuntimeReaderKind? SpecifiedRuntime => otherModuleOptions.SpecifiedRuntime;

		StrongBox<RidList>? moduleRidList;

		readonly SimpleLazyList<ModuleDefMD2> listModuleDefMD;
		readonly SimpleLazyList<TypeRefMD> listTypeRefMD;
		readonly SimpleLazyList<TypeDefMD> listTypeDefMD;
		readonly SimpleLazyList<FieldDefMD> listFieldDefMD;
		readonly SimpleLazyList<MethodDefMD> listMethodDefMD;
		readonly SimpleLazyList<ParamDefMD> listParamDefMD;
		readonly SimpleLazyList2<InterfaceImplMD> listInterfaceImplMD;
		readonly SimpleLazyList2<MemberRefMD> listMemberRefMD;
		readonly SimpleLazyList<ConstantMD> listConstantMD;
		readonly SimpleLazyList<DeclSecurityMD> listDeclSecurityMD;
		readonly SimpleLazyList<ClassLayoutMD> listClassLayoutMD;
		readonly SimpleLazyList2<StandAloneSigMD> listStandAloneSigMD;
		readonly SimpleLazyList<EventDefMD> listEventDefMD;
		readonly SimpleLazyList<PropertyDefMD> listPropertyDefMD;
		readonly SimpleLazyList<ModuleRefMD> listModuleRefMD;
		readonly SimpleLazyList2<TypeSpecMD> listTypeSpecMD;
		readonly SimpleLazyList<ImplMapMD> listImplMapMD;
		readonly SimpleLazyList<AssemblyDefMD> listAssemblyDefMD;
		readonly SimpleLazyList<AssemblyRefMD> listAssemblyRefMD;
		readonly SimpleLazyList<FileDefMD> listFileDefMD;
		readonly SimpleLazyList<ExportedTypeMD> listExportedTypeMD;
		readonly SimpleLazyList<ManifestResourceMD> listManifestResourceMD;
		readonly SimpleLazyList<GenericParamMD> listGenericParamMD;
		readonly SimpleLazyList2<MethodSpecMD> listMethodSpecMD;
		readonly SimpleLazyList2<GenericParamConstraintMD> listGenericParamConstraintMD;

		/// <summary>
		/// Gets/sets the method decrypter
		/// </summary>
		public IMethodDecrypter? MethodDecrypter { get; set; }

		/// <summary>
		/// Gets/sets the string decrypter
		/// </summary>
		public IStringDecrypter? StringDecrypter { get; set; }

		/// <summary>
		/// Returns the .NET metadata interface
		/// </summary>
		public Metadata Metadata => metadata;

		/// <summary>
		/// Returns the #~ or #- tables stream
		/// </summary>
		public TablesStream TablesStream => metadata.TablesStream;

		/// <summary>
		/// Returns the #Strings stream
		/// </summary>
		public StringsStream StringsStream => metadata.StringsStream;

		/// <summary>
		/// Returns the #Blob stream
		/// </summary>
		public BlobStream BlobStream => metadata.BlobStream;

		/// <summary>
		/// Returns the #GUID stream
		/// </summary>
		public GuidStream GuidStream => metadata.GuidStream;

		/// <summary>
		/// Returns the #US stream
		/// </summary>
		public USStream USStream => metadata.USStream;

		/// <inheritdoc/>
		protected override void InitializeTypes() {
			var list = Metadata.GetNonNestedClassRidList();
			var tmp = new LazyList<TypeDef, RidList>(list.Count, this, list, (list2, index) => ResolveTypeDef(list2[index])!);
			Interlocked.CompareExchange(ref types, tmp, null);
		}

		/// <inheritdoc/>
		protected override void InitializeExportedTypes() {
			var list = Metadata.GetExportedTypeRidList();
			var tmp = new LazyList<ExportedType, RidList>(list.Count, list, (list2, i) => ResolveExportedType(list2[i])!);
			Interlocked.CompareExchange(ref exportedTypes, tmp, null);
		}

		/// <inheritdoc/>
		protected override void InitializeResources() {
			var table = TablesStream.ManifestResourceTable;
			var tmp = new ResourceCollection((int)table.Rows, null, (ctx, i) => CreateResource((uint)i + 1));
			Interlocked.CompareExchange(ref resources, tmp, null);
		}

		/// <inheritdoc/>
		protected override Win32Resources? GetWin32Resources_NoLock() => metadata.PEImage.Win32Resources;

		/// <inheritdoc/>
		protected override VTableFixups? GetVTableFixups_NoLock() {
			var vtableFixupsInfo = metadata.ImageCor20Header.VTableFixups;
			if (vtableFixupsInfo.VirtualAddress == 0 || vtableFixupsInfo.Size == 0)
				return null;
			return new VTableFixups(this);
		}

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a file
		/// </summary>
		/// <param name="fileName">File name of an existing .NET module/assembly</param>
		/// <param name="context">Module context or <c>null</c></param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		public static ModuleDefMD Load(string fileName, ModuleContext? context) => Load(fileName, new ModuleCreationOptions(context));

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a file
		/// </summary>
		/// <param name="fileName">File name of an existing .NET module/assembly</param>
		/// <param name="options">Module creation options or <c>null</c></param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		public static ModuleDefMD Load(string fileName, ModuleCreationOptions? options = null) => Load(() => MetadataFactory.Load(fileName, options?.SpecifiedRuntime, options?.MetadataReaderOptions ?? MetadataReaderOptions.None), options);

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a byte[]
		/// </summary>
		/// <param name="data">Contents of a .NET module/assembly</param>
		/// <param name="context">Module context or <c>null</c></param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		public static ModuleDefMD Load(byte[] data, ModuleContext? context) => Load(data, new ModuleCreationOptions(context));

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a byte[]
		/// </summary>
		/// <param name="data">Contents of a .NET module/assembly</param>
		/// <param name="options">Module creation options or <c>null</c></param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		public static ModuleDefMD Load(byte[] data, ModuleCreationOptions? options = null) => Load(() => MetadataFactory.Load(data, options?.SpecifiedRuntime, options?.MetadataReaderOptions ?? MetadataReaderOptions.None), options);

		// The callers of the LoadUnsafe() methods must make sure that the memory is readable. The methods don't need the 'unsafe'
		// modifier in this version of C#. It makes no difference to the callers, but if this assembly is compiled with the
		// updated memory safety rules of C# 16, they must call the methods in an unsafe context.

		internal const string LoadAddressObsoleteMessage = "Use LoadUnsafe() instead. It terminates the process if it reads memory that isn't mapped.";
		const string LoadModuleObsoleteMessage = "Use Load(mod.FullyQualifiedName) instead if the module has a file, or LoadUnsafe() to read the module in memory. " +
			"LoadUnsafe() terminates the process if it reads memory that isn't mapped.";

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a reflection module
		/// </summary>
		/// <remarks>This is unsafe: the memory of the loaded module is read with a pointer. If dnlib reads memory that isn't mapped,
		/// that's an access violation, which can't be caught: it terminates the process. This can happen if
		/// <list type="bullet">
		/// <item><description>the module was loaded from a byte array and its image layout is guessed wrong</description></item>
		/// <item><description>the PE headers or the metadata are invalid, eg. they were changed or erased after the module was loaded</description></item>
		/// <item><description>the module is unloaded before the created module is disposed: it's read lazily</description></item>
		/// </list>
		/// If the module has a file and you don't need what's in memory, use
		/// <c>Load(mod.FullyQualifiedName)</c> instead, it's safe. If the runtime has no address of the module, its file is read.</remarks>
		/// <param name="mod">An existing reflection module</param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		[RequiresAssemblyFiles("The module must have been loaded from a file. Use one of the other Load() overloads in single-file apps.")]
		public static unsafe ModuleDefMD LoadUnsafe(System.Reflection.Module mod) => LoadUnsafe(mod, (ModuleCreationOptions?)null, GetImageLayout(mod));

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a reflection module
		/// </summary>
		/// <param name="mod">An existing reflection module</param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		[Obsolete(LoadModuleObsoleteMessage)]
		[EditorBrowsable(EditorBrowsableState.Never)]
		[RequiresAssemblyFiles("The module must have been loaded from a file. Use one of the other Load() overloads in single-file apps.")]
		public static ModuleDefMD Load(System.Reflection.Module mod) => LoadUnsafe(mod);

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a reflection module
		/// </summary>
		/// <remarks>This is unsafe: the memory of the loaded module is read with a pointer. If dnlib reads memory that isn't mapped,
		/// that's an access violation, which can't be caught: it terminates the process. This can happen if
		/// <list type="bullet">
		/// <item><description>the module was loaded from a byte array and its image layout is guessed wrong</description></item>
		/// <item><description>the PE headers or the metadata are invalid, eg. they were changed or erased after the module was loaded</description></item>
		/// <item><description>the module is unloaded before the created module is disposed: it's read lazily</description></item>
		/// </list>
		/// If the module has a file and you don't need what's in memory, use
		/// <c>Load(mod.FullyQualifiedName)</c> instead, it's safe. If the runtime has no address of the module, its file is read.</remarks>
		/// <param name="mod">An existing reflection module</param>
		/// <param name="context">Module context or <c>null</c></param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		[RequiresAssemblyFiles("The module must have been loaded from a file. Use one of the other Load() overloads in single-file apps.")]
		public static unsafe ModuleDefMD LoadUnsafe(System.Reflection.Module mod, ModuleContext? context) => LoadUnsafe(mod, new ModuleCreationOptions(context), GetImageLayout(mod));

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a reflection module
		/// </summary>
		/// <param name="mod">An existing reflection module</param>
		/// <param name="context">Module context or <c>null</c></param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		[Obsolete(LoadModuleObsoleteMessage)]
		[EditorBrowsable(EditorBrowsableState.Never)]
		[RequiresAssemblyFiles("The module must have been loaded from a file. Use one of the other Load() overloads in single-file apps.")]
		public static ModuleDefMD Load(System.Reflection.Module mod, ModuleContext? context) => LoadUnsafe(mod, context);

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a reflection module
		/// </summary>
		/// <remarks>This is unsafe: the memory of the loaded module is read with a pointer. If dnlib reads memory that isn't mapped,
		/// that's an access violation, which can't be caught: it terminates the process. This can happen if
		/// <list type="bullet">
		/// <item><description>the module was loaded from a byte array and its image layout is guessed wrong</description></item>
		/// <item><description>the PE headers or the metadata are invalid, eg. they were changed or erased after the module was loaded</description></item>
		/// <item><description>the module is unloaded before the created module is disposed: it's read lazily</description></item>
		/// </list>
		/// If the module has a file and you don't need what's in memory, use
		/// <c>Load(mod.FullyQualifiedName)</c> instead, it's safe. If the runtime has no address of the module, its file is read.</remarks>
		/// <param name="mod">An existing reflection module</param>
		/// <param name="options">Module creation options or <c>null</c></param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		[RequiresAssemblyFiles("The module must have been loaded from a file. Use one of the other Load() overloads in single-file apps.")]
		public static unsafe ModuleDefMD LoadUnsafe(System.Reflection.Module mod, ModuleCreationOptions? options) => LoadUnsafe(mod, options, GetImageLayout(mod));

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a reflection module
		/// </summary>
		/// <param name="mod">An existing reflection module</param>
		/// <param name="options">Module creation options or <c>null</c></param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		[Obsolete(LoadModuleObsoleteMessage)]
		[EditorBrowsable(EditorBrowsableState.Never)]
		[RequiresAssemblyFiles("The module must have been loaded from a file. Use one of the other Load() overloads in single-file apps.")]
		public static ModuleDefMD Load(System.Reflection.Module mod, ModuleCreationOptions? options) => LoadUnsafe(mod, options);

		// The layout of the image that the runtime loaded. A module from a file was loaded by the OS loader: memory
		// layout. Its memory isn't read: it can have pages without memory (eg. between the headers and the first
		// section), and .NET can't catch an access violation. A module from a byte array (its name is "<Unknown>")
		// has the file layout, but CoreCLR loads it like a file (memory layout) if it has writable sections or
		// native code (R2R). Both are memory without holes: a copy of the byte array, or SizeOfImage bytes that
		// CoreCLR allocated and copied the sections to. If there's no image, the layout doesn't matter.
		[RequiresAssemblyFiles]
		static ImageLayout GetImageLayout(System.Reflection.Module mod) {
			var addr = GetModuleHandle(mod);
			if (!HasImage(addr) || !HasNoFile(mod))
				return ImageLayout.Memory;
			return GetImageLayout(addr, canHaveHoles: false);
		}

		static bool HasImage(IntPtr moduleHandle) => moduleHandle != IntPtr.Zero && moduleHandle != new IntPtr(-1);

		/// <summary>
		/// Gets the layout of a .NET image in memory: <see cref="ImageLayout.File"/> if its .NET header and metadata
		/// are at their file offsets, else <see cref="ImageLayout.Memory"/>. The memory is read with a pointer and an
		/// access violation can't be caught, so it only reads what's in the image whatever its layout is: usually the file
		/// offsets are (in the file, and before the RVA if it's loaded), but the RVA of an image with the file layout can be
		/// after its end.
		/// </summary>
		/// <param name="addr">Address of the image</param>
		/// <param name="canHaveHoles"><c>true</c> if the image could've been loaded by the OS loader: there can be pages without
		/// memory between the headers and the sections. If nothing can be read safely, the result is
		/// <see cref="ImageLayout.Memory"/>. <c>false</c> if all memory up to the image's size (or the file's size if it has the
		/// file layout) is readable.</param>
		internal static ImageLayout GetImageLayout(IntPtr addr, bool canHaveHoles) {
			try {
				using var peImage = PEImage.LoadUnsafe(addr, ImageLayout.File, verify: true);
				var dataDirs = peImage.ImageNTHeaders.OptionalHeader.DataDirectories;
				if (dataDirs.Length <= 14 || dataDirs[14].VirtualAddress == 0)
					return ImageLayout.Memory;
				const uint headerSize = 0x48;
				var cor20Rva = dataDirs[14].VirtualAddress;
				var cor20Offset = peImage.ToFileOffset(cor20Rva);
				if (cor20Offset == 0)
					return ImageLayout.Memory;

				if (canHaveHoles && !peImage.IsInLoadedImage((uint)cor20Offset, headerSize)) {
					// It's only in memory if it's the file layout. Check if it's at the RVA.
					if (!peImage.IsInFile((uint)cor20Rva, headerSize))
						return ImageLayout.Memory;
					return IsDotNetHeader(peImage, (FileOffset)(uint)cor20Rva) ? ImageLayout.Memory : ImageLayout.File;
				}

				var reader = peImage.CreateReader(cor20Offset, headerSize);
				// Its size field isn't checked, Mono ignores it
				reader.Position = 8;
				var metadataRva = (RVA)reader.ReadUInt32();
				var metadataOffset = peImage.ToFileOffset(metadataRva);
				if (metadataOffset == 0)
					return ImageLayout.Memory;
				// The same positions in both layouts. The sections after them can still have different positions (C++/CLI files).
				if ((uint)cor20Offset == (uint)cor20Rva && (uint)metadataOffset == (uint)metadataRva)
					return GetImageLayoutFromNativeData(peImage, canHaveHoles);
				if (canHaveHoles && !peImage.IsInLoadedImage((uint)metadataOffset, 4)) {
					// It's only in memory if it's the file layout. Check which header is valid.
					if ((uint)cor20Offset == (uint)cor20Rva)
						return ImageLayout.Memory;
					bool isFile = IsDotNetHeader(peImage, cor20Offset) ||
							(peImage.IsInFile((uint)cor20Rva, headerSize) && !HasMetadataAddress(peImage, (FileOffset)(uint)cor20Rva));
					return isFile ? ImageLayout.File : ImageLayout.Memory;
				}
				// "BSJB"
				return peImage.CreateReader(metadataOffset, 4).ReadUInt32() == 0x424A5342 ? ImageLayout.File : ImageLayout.Memory;
			}
			catch (Exception ex) when (ex is BadImageFormatException or IOException or ArgumentException) {
				// Not valid at the file offsets
				return ImageLayout.Memory;
			}
		}

		// Checks where the Win32 resources or the relocations are
		static ImageLayout GetImageLayoutFromNativeData(PEImage peImage, bool canHaveHoles) {
			const int resourceDirectory = 2, relocationDirectory = 5;
			var dataDirs = peImage.ImageNTHeaders.OptionalHeader.DataDirectories;
			foreach (int index in new[] { resourceDirectory, relocationDirectory }) {
				var rva = dataDirs[index].VirtualAddress;
				var offset = peImage.ToFileOffset(rva);
				uint size = index == resourceDirectory ? 0x18U : 8;
				if (rva == 0 || offset == 0 || (uint)offset == (uint)rva)
					continue;
				bool IsValid(uint position) => index == resourceDirectory ? IsResourceDirectory(peImage, position, size) : IsRelocationBlock(peImage, position, size);
				// Only read what's in the image whatever its layout is
				if (peImage.IsInFile((uint)offset, size) && (!canHaveHoles || peImage.IsInLoadedImage((uint)offset, size)) && IsValid((uint)offset))
					return ImageLayout.File;
				if (peImage.IsInFile((uint)rva, size) && IsValid((uint)rva))
					return ImageLayout.Memory;
			}
			return ImageLayout.Memory;
		}

		// The root directory: at least one entry, and the first one is a type whose directory is after the root directory
		static bool IsResourceDirectory(PEImage peImage, uint position, uint size) {
			var reader = peImage.CreateReader((FileOffset)position, size);
			reader.Position = 12;
			int count = reader.ReadUInt16() + reader.ReadUInt16();
			reader.Position += 4;
			uint directory = reader.ReadUInt32();
			return count != 0 && (directory & 0x80000000) != 0 && (directory & 0x7FFFFFFF) >= 16 + (uint)count * 8 &&
				(directory & 0x7FFFFFFF) < peImage.ImageNTHeaders.OptionalHeader.SizeOfImage;
		}

		static bool IsRelocationBlock(PEImage peImage, uint position, uint size) {
			var reader = peImage.CreateReader((FileOffset)position, size);
			uint page = reader.ReadUInt32(), blockSize = reader.ReadUInt32();
			uint imageSize = peImage.ImageNTHeaders.OptionalHeader.SizeOfImage;
			return page != 0 && (page & 0xFFF) == 0 && page < imageSize && blockSize > 8 && (blockSize & 3) == 0 && blockSize <= 8 + 0x1000 * 2;
		}

		static bool IsDotNetHeader(PEImage peImage, FileOffset offset) {
			var reader = peImage.CreateReader(offset, 0x48);
			return reader.ReadUInt32() == 0x48 && HasMetadataAddress(peImage, offset);
		}

		static bool HasMetadataAddress(PEImage peImage, FileOffset offset) {
			var reader = peImage.CreateReader(offset, 0x48);
			reader.Position = 8;
			return peImage.ToFileOffset((RVA)reader.ReadUInt32()) != 0;
		}

		// A dynamic module or a module that was loaded from a byte array: there's no file to read. A dynamic module's
		// name is "<In Memory Module>" (.NET Framework) or "RefEmit_InMemoryManifestModule" (.NET, it's a
		// ModuleBuilder), the name of a module from a byte array is "<Unknown>" (Mono: "data-0x" and its address).
		// The name of a module from a file is its full path.
		[RequiresAssemblyFiles]
		internal static bool HasNoFile(System.Reflection.Module mod) {
			var location = mod.FullyQualifiedName;
			if (String2.IsNullOrEmpty(location) || location[0] == '<' || mod is System.Reflection.Emit.ModuleBuilder)
				return true;
			try {
				return !Path.IsPathRooted(location);
			}
			catch (ArgumentException) {
				// Invalid path chars (.NET Framework)
				return true;
			}
		}

		// The file name w/o path of a reflection module, which is what File rows and ModuleRefs refer to. If there's
		// no file (eg. it was loaded from a byte array), it's the name in its metadata, like ModuleDef.GetFileName()
		// uses Name if there's no Location.
		[UnconditionalSuppressMessage("SingleFile", "IL3002", Justification = "Modules in a single-file bundle have no file " +
			"(FullyQualifiedName is \"<Unknown>\"), so the name in the metadata is used.")]
		internal static string GetFileName(System.Reflection.Module mod) => HasNoFile(mod) ? mod.ScopeName : mod.Name;

		// The name that a ModuleRef uses to refer to a reflection module, see ModuleDef.GetModuleRefName()
		internal static string GetModuleRefName(System.Reflection.Module mod) =>
			mod.Assembly.ManifestModule == mod ? mod.ScopeName : GetFileName(mod);

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a reflection module
		/// </summary>
		/// <remarks>This is unsafe: the memory of the loaded module is read with a pointer. If dnlib reads memory that isn't mapped,
		/// that's an access violation, which can't be caught: it terminates the process. This can happen if
		/// <list type="bullet">
		/// <item><description><paramref name="imageLayout"/> is wrong</description></item>
		/// <item><description>the PE headers or the metadata are invalid, eg. they were changed or erased after the module was loaded</description></item>
		/// <item><description>the module is unloaded before the created module is disposed: it's read lazily</description></item>
		/// </list>
		/// If the module has a file and you don't need what's in memory, use
		/// <c>Load(mod.FullyQualifiedName)</c> instead, it's safe. If the runtime has no address of the module, its file is read.</remarks>
		/// <param name="mod">An existing reflection module</param>
		/// <param name="context">Module context or <c>null</c></param>
		/// <param name="imageLayout">Image layout of the module in memory</param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		[RequiresAssemblyFiles("The module must have been loaded from a file. Use one of the other Load() overloads in single-file apps.")]
		public static unsafe ModuleDefMD LoadUnsafe(System.Reflection.Module mod, ModuleContext? context, ImageLayout imageLayout) => LoadUnsafe(mod, new ModuleCreationOptions(context), imageLayout);

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a reflection module
		/// </summary>
		/// <param name="mod">An existing reflection module</param>
		/// <param name="context">Module context or <c>null</c></param>
		/// <param name="imageLayout">Image layout of the module in memory</param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		[Obsolete(LoadModuleObsoleteMessage)]
		[EditorBrowsable(EditorBrowsableState.Never)]
		[RequiresAssemblyFiles("The module must have been loaded from a file. Use one of the other Load() overloads in single-file apps.")]
		public static ModuleDefMD Load(System.Reflection.Module mod, ModuleContext? context, ImageLayout imageLayout) => LoadUnsafe(mod, context, imageLayout);

		[RequiresAssemblyFiles]
		static IntPtr GetModuleHandle(System.Reflection.Module mod) {
#if NETSTANDARD
			var GetHINSTANCE = typeof(Marshal).GetMethod("GetHINSTANCE", [typeof(System.Reflection.Module)]);
			if (GetHINSTANCE is null)
				return IntPtr.Zero;

			return (IntPtr)GetHINSTANCE.Invoke(null, new[] { mod });
#else
			return Marshal.GetHINSTANCE(mod);
#endif
		}

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a reflection module
		/// </summary>
		/// <remarks>This is unsafe: the memory of the loaded module is read with a pointer. If dnlib reads memory that isn't mapped,
		/// that's an access violation, which can't be caught: it terminates the process. This can happen if
		/// <list type="bullet">
		/// <item><description><paramref name="imageLayout"/> is wrong</description></item>
		/// <item><description>the PE headers or the metadata are invalid, eg. they were changed or erased after the module was loaded</description></item>
		/// <item><description>the module is unloaded before the created module is disposed: it's read lazily</description></item>
		/// </list>
		/// If the module has a file and you don't need what's in memory, use
		/// <c>Load(mod.FullyQualifiedName)</c> instead, it's safe. If the runtime has no address of the module, its file is read.</remarks>
		/// <param name="mod">An existing reflection module</param>
		/// <param name="options">Module creation options or <c>null</c></param>
		/// <param name="imageLayout">Image layout of the module in memory</param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		[RequiresAssemblyFiles("The module must have been loaded from a file. Use one of the other Load() overloads in single-file apps.")]
		public static unsafe ModuleDefMD LoadUnsafe(System.Reflection.Module mod, ModuleCreationOptions? options, ImageLayout imageLayout) {
			IntPtr addr;
			bool hasImage;
			try {
				addr = GetModuleHandle(mod);
				hasImage = HasImage(addr);
				if (!hasImage && HasNoFile(mod))
					throw new InvalidOperationException($"Module {mod} has no HINSTANCE");
			}
			catch {
				DisposePdbData(options);
				throw;
			}
			return hasImage ? LoadUnsafe(addr, options, imageLayout) : Load(mod.FullyQualifiedName, options);
		}

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a reflection module
		/// </summary>
		/// <param name="mod">An existing reflection module</param>
		/// <param name="options">Module creation options or <c>null</c></param>
		/// <param name="imageLayout">Image layout of the module in memory</param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		[Obsolete(LoadModuleObsoleteMessage)]
		[EditorBrowsable(EditorBrowsableState.Never)]
		[RequiresAssemblyFiles("The module must have been loaded from a file. Use one of the other Load() overloads in single-file apps.")]
		public static ModuleDefMD Load(System.Reflection.Module mod, ModuleCreationOptions? options, ImageLayout imageLayout) => LoadUnsafe(mod, options, imageLayout);

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a memory location
		/// </summary>
		/// <remarks>This is unsafe: the memory is read with a pointer. If dnlib reads memory that isn't mapped, that's an access
		/// violation, which can't be caught: it terminates the process. This can happen if
		/// <list type="bullet">
		/// <item><description>the image layout is guessed and the guess is wrong. Use an overload with an <see cref="ImageLayout"/> parameter if you know it.</description></item>
		/// <item><description>the PE headers or the metadata are invalid, eg. they were changed or erased after the image was loaded</description></item>
		/// <item><description>the memory is unmapped or freed before the module is disposed: the module is read lazily</description></item>
		/// </list>
		/// If you know the size of the memory, use a <see cref="PEImage"/> constructor with a length instead, or copy the memory to a
		/// byte array.</remarks>
		/// <param name="addr">Address of a .NET module/assembly</param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		public static unsafe ModuleDefMD LoadUnsafe(IntPtr addr) => Load(MetadataFactory.Load(addr, null), (ModuleCreationOptions?)null);

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a memory location
		/// </summary>
		/// <param name="addr">Address of a .NET module/assembly</param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		[Obsolete(LoadAddressObsoleteMessage)]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public static ModuleDefMD Load(IntPtr addr) => LoadUnsafe(addr);

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a memory location
		/// </summary>
		/// <remarks>This is unsafe: the memory is read with a pointer. If dnlib reads memory that isn't mapped, that's an access
		/// violation, which can't be caught: it terminates the process. This can happen if
		/// <list type="bullet">
		/// <item><description>the image layout is guessed and the guess is wrong. Use an overload with an <see cref="ImageLayout"/> parameter if you know it.</description></item>
		/// <item><description>the PE headers or the metadata are invalid, eg. they were changed or erased after the image was loaded</description></item>
		/// <item><description>the memory is unmapped or freed before the module is disposed: the module is read lazily</description></item>
		/// </list>
		/// If you know the size of the memory, use a <see cref="PEImage"/> constructor with a length instead, or copy the memory to a
		/// byte array.</remarks>
		/// <param name="addr">Address of a .NET module/assembly</param>
		/// <param name="context">Module context or <c>null</c></param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		public static unsafe ModuleDefMD LoadUnsafe(IntPtr addr, ModuleContext? context) => Load(MetadataFactory.Load(addr, null), new ModuleCreationOptions(context));

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a memory location
		/// </summary>
		/// <param name="addr">Address of a .NET module/assembly</param>
		/// <param name="context">Module context or <c>null</c></param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		[Obsolete(LoadAddressObsoleteMessage)]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public static ModuleDefMD Load(IntPtr addr, ModuleContext? context) => LoadUnsafe(addr, context);

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a memory location
		/// </summary>
		/// <remarks>This is unsafe: the memory is read with a pointer. If dnlib reads memory that isn't mapped, that's an access
		/// violation, which can't be caught: it terminates the process. This can happen if
		/// <list type="bullet">
		/// <item><description>the image layout is guessed and the guess is wrong. Use an overload with an <see cref="ImageLayout"/> parameter if you know it.</description></item>
		/// <item><description>the PE headers or the metadata are invalid, eg. they were changed or erased after the image was loaded</description></item>
		/// <item><description>the memory is unmapped or freed before the module is disposed: the module is read lazily</description></item>
		/// </list>
		/// If you know the size of the memory, use a <see cref="PEImage"/> constructor with a length instead, or copy the memory to a
		/// byte array.</remarks>
		/// <param name="addr">Address of a .NET module/assembly</param>
		/// <param name="options">Module creation options or <c>null</c></param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		public static unsafe ModuleDefMD LoadUnsafe(IntPtr addr, ModuleCreationOptions? options) => Load(() => MetadataFactory.Load(addr, options?.SpecifiedRuntime, options?.MetadataReaderOptions ?? MetadataReaderOptions.None), options);

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a memory location
		/// </summary>
		/// <param name="addr">Address of a .NET module/assembly</param>
		/// <param name="options">Module creation options or <c>null</c></param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		[Obsolete(LoadAddressObsoleteMessage)]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public static ModuleDefMD Load(IntPtr addr, ModuleCreationOptions? options) => LoadUnsafe(addr, options);

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance
		/// </summary>
		/// <param name="peImage">PE image. The new module owns it: it's disposed when the module is disposed, and
		/// also if this method throws.</param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		public static ModuleDefMD Load(IPEImage peImage) => Load(LoadMetadata(peImage, null), (ModuleCreationOptions?)null);

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance
		/// </summary>
		/// <param name="peImage">PE image. The new module owns it: it's disposed when the module is disposed, and
		/// also if this method throws.</param>
		/// <param name="context">Module context or <c>null</c></param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		public static ModuleDefMD Load(IPEImage peImage, ModuleContext? context) => Load(LoadMetadata(peImage, null), new ModuleCreationOptions(context));

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance
		/// </summary>
		/// <param name="peImage">PE image. The new module owns it: it's disposed when the module is disposed, and
		/// also if this method throws. Don't use it for another module or metadata with another <see cref="ModuleCreationOptions.Runtime"/>.</param>
		/// <param name="options">Module creation options or <c>null</c></param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		public static ModuleDefMD Load(IPEImage peImage, ModuleCreationOptions? options) => Load(() => LoadMetadata(peImage, options?.SpecifiedRuntime, options?.MetadataReaderOptions ?? MetadataReaderOptions.None), options);

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a memory location
		/// </summary>
		/// <remarks>This is unsafe: the memory is read with a pointer. If dnlib reads memory that isn't mapped, that's an access
		/// violation, which can't be caught: it terminates the process. This can happen if
		/// <list type="bullet">
		/// <item><description><paramref name="imageLayout"/> is wrong</description></item>
		/// <item><description>the PE headers or the metadata are invalid, eg. they were changed or erased after the image was loaded</description></item>
		/// <item><description>the memory is unmapped or freed before the module is disposed: the module is read lazily</description></item>
		/// </list>
		/// If you know the size of the memory, use a <see cref="PEImage"/> constructor with a length instead, or copy the memory to a
		/// byte array.</remarks>
		/// <param name="addr">Address of a .NET module/assembly</param>
		/// <param name="context">Module context or <c>null</c></param>
		/// <param name="imageLayout">Image layout of the file in memory</param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		public static unsafe ModuleDefMD LoadUnsafe(IntPtr addr, ModuleContext? context, ImageLayout imageLayout) => Load(MetadataFactory.Load(addr, imageLayout, null), new ModuleCreationOptions(context));

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a memory location
		/// </summary>
		/// <param name="addr">Address of a .NET module/assembly</param>
		/// <param name="context">Module context or <c>null</c></param>
		/// <param name="imageLayout">Image layout of the file in memory</param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		[Obsolete(LoadAddressObsoleteMessage)]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public static ModuleDefMD Load(IntPtr addr, ModuleContext? context, ImageLayout imageLayout) => LoadUnsafe(addr, context, imageLayout);

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a memory location
		/// </summary>
		/// <remarks>This is unsafe: the memory is read with a pointer. If dnlib reads memory that isn't mapped, that's an access
		/// violation, which can't be caught: it terminates the process. This can happen if
		/// <list type="bullet">
		/// <item><description><paramref name="imageLayout"/> is wrong</description></item>
		/// <item><description>the PE headers or the metadata are invalid, eg. they were changed or erased after the image was loaded</description></item>
		/// <item><description>the memory is unmapped or freed before the module is disposed: the module is read lazily</description></item>
		/// </list>
		/// If you know the size of the memory, use a <see cref="PEImage"/> constructor with a length instead, or copy the memory to a
		/// byte array.</remarks>
		/// <param name="addr">Address of a .NET module/assembly</param>
		/// <param name="options">Module creation options or <c>null</c></param>
		/// <param name="imageLayout">Image layout of the file in memory</param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		public static unsafe ModuleDefMD LoadUnsafe(IntPtr addr, ModuleCreationOptions? options, ImageLayout imageLayout) => Load(() => MetadataFactory.Load(addr, imageLayout, options?.SpecifiedRuntime, options?.MetadataReaderOptions ?? MetadataReaderOptions.None), options);

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a memory location
		/// </summary>
		/// <param name="addr">Address of a .NET module/assembly</param>
		/// <param name="options">Module creation options or <c>null</c></param>
		/// <param name="imageLayout">Image layout of the file in memory</param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		[Obsolete(LoadAddressObsoleteMessage)]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public static ModuleDefMD Load(IntPtr addr, ModuleCreationOptions? options, ImageLayout imageLayout) => LoadUnsafe(addr, options, imageLayout);

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a stream
		/// </summary>
		/// <remarks>This will read all bytes from the stream and call <see cref="Load(byte[],ModuleCreationOptions)"/>.
		/// It's better to use one of the other Load() methods.</remarks>
		/// <param name="stream">The stream (owned by caller)</param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		/// <exception cref="ArgumentNullException">If <paramref name="stream"/> is <c>null</c></exception>
		public static ModuleDefMD Load(Stream stream) => Load(stream, (ModuleCreationOptions?)null);

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a stream
		/// </summary>
		/// <remarks>This will read all bytes from the stream and call <see cref="Load(byte[],ModuleContext)"/>.
		/// It's better to use one of the other Load() methods.</remarks>
		/// <param name="stream">The stream (owned by caller)</param>
		/// <param name="context">Module context or <c>null</c></param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		/// <exception cref="ArgumentNullException">If <paramref name="stream"/> is <c>null</c></exception>
		public static ModuleDefMD Load(Stream stream, ModuleContext? context) => Load(stream, new ModuleCreationOptions(context));

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a stream
		/// </summary>
		/// <remarks>This will read all bytes from the stream and call <see cref="Load(byte[],ModuleContext)"/>.
		/// It's better to use one of the other Load() methods.</remarks>
		/// <param name="stream">The stream (owned by caller)</param>
		/// <param name="options">Module creation options or <c>null</c></param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance</returns>
		/// <exception cref="ArgumentNullException">If <paramref name="stream"/> is <c>null</c></exception>
		public static ModuleDefMD Load(Stream stream, ModuleCreationOptions? options) {
			byte[] data;
			try {
				if (stream is null)
					throw new ArgumentNullException(nameof(stream));
				if (stream.Length > int.MaxValue)
					throw new ArgumentException("Stream is too big");
				data = new byte[(int)stream.Length];
				stream.Position = 0;
				StreamUtils.ReadAll(stream, data, 0, data.Length);
			}
			catch {
				DisposePdbData(options);
				throw;
			}
			return Load(data, options);
		}

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from a <see cref="Metadata"/>
		/// </summary>
		/// <param name="metadata">The metadata</param>
		/// <param name="options">Module creation options or <c>null</c></param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance that now owns <paramref name="metadata"/></returns>
		internal static ModuleDefMD Load(MetadataBase metadata, ModuleCreationOptions? options) {
			ModuleDefMD module;
			try {
				module = new(metadata, options);
			}
			catch {
				// It owns the metadata (and the metadata owns the PE image): nobody else can dispose it, and a
				// file would stay memory mapped until the garbage collector finalizes it
				metadata.Dispose();
				DisposePdbData(options);
				throw;
			}
			try {
				// It disposes the PDB data itself if it throws
				module.InitializePdb(options ?? ModuleCreationOptions.Default);
			}
			catch {
				metadata.Dispose();
				throw;
			}
			return module;
		}

		/// <summary>
		/// Creates a <see cref="ModuleDefMD"/> instance from metadata that is created first. The new module owns the
		/// PDB data in <paramref name="options"/> from the start: it's also disposed if no metadata could be created.
		/// </summary>
		static ModuleDefMD Load(Func<MetadataBase> loadMetadata, ModuleCreationOptions? options) {
			MetadataBase metadata;
			try {
				metadata = loadMetadata();
			}
			catch {
				DisposePdbData(options);
				throw;
			}
			return Load(metadata, options);
		}

		/// <summary>
		/// Disposes the PDB data of the caller (<see cref="ModuleCreationOptions.PdbFileOrData"/>) if no module could
		/// be created: the module would have owned it, and nobody else can know that it must be disposed
		/// </summary>
		static void DisposePdbData(ModuleCreationOptions? options) =>
			(options?.PdbFileOrData as DataReaderFactory)?.Dispose();

		/// <summary>
		/// Creates the metadata of a PE image of the caller. <see cref="Load(IPEImage, ModuleCreationOptions)"/>
		/// owns the PE image from the start: it's also disposed if no metadata could be created.
		/// </summary>
		static MetadataBase LoadMetadata(IPEImage peImage, CLRRuntimeReaderKind? runtime, MetadataReaderOptions options = MetadataReaderOptions.None) {
			try {
				return MetadataFactory.Load(peImage, runtime, options);
			}
			catch {
				peImage?.Dispose();
				throw;
			}
		}

		/// <summary>
		/// <c>true</c> if the module was read with <see cref="CLRRuntimeReaderKind.Mono"/>: where Mono and the CLR
		/// use metadata in another way, Mono's way is used
		/// </summary>
		internal bool IsReadLikeMono { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="metadata">The metadata</param>
		/// <param name="options">Module creation options or <c>null</c></param>
		ModuleDefMD(MetadataBase metadata, ModuleCreationOptions? options)
			: base(null, 1) {
			options ??= ModuleCreationOptions.Default;
			this.metadata = metadata;
			context = options.Context;
			// The PDB options aren't copied, they're for the PDB of this module. If TryToLoadPdbFromDisk is false, the
			// caller can load that PDB later with LoadPdb(), and doesn't expect that the other modules have no PDB.
			otherModuleOptions = new ModuleCreationOptions {
				CorLibAssemblyRef = options.CorLibAssemblyRef,
				SpecifiedRuntime = options.SpecifiedRuntime,
				MethodBodyReaderOptions = options.MethodBodyReaderOptions,
				MetadataReaderOptions = options.MetadataReaderOptions,
			};
			methodBodyReaderOptions = options.MethodBodyReaderOptions;
			IsReadLikeMono = options.Runtime == CLRRuntimeReaderKind.Mono;
			methodBodyReaderOptions |= IsReadLikeMono ? MethodBodyReaderOptions.DontReadStargAsStloc : MethodBodyReaderOptions.NoPrefixHasNoOperand;

			var ts = metadata.TablesStream;

			listModuleDefMD = new SimpleLazyList<ModuleDefMD2>(ts.ModuleTable.Rows, rid2 => rid2 == 1 ? this : new ModuleDefMD2(this, rid2));
			listTypeRefMD = new SimpleLazyList<TypeRefMD>(ts.TypeRefTable.Rows, rid2 => new TypeRefMD(this, rid2));
			listTypeDefMD = new SimpleLazyList<TypeDefMD>(ts.TypeDefTable.Rows, rid2 => new TypeDefMD(this, rid2));
			listFieldDefMD = new SimpleLazyList<FieldDefMD>(ts.FieldTable.Rows, rid2 => new FieldDefMD(this, rid2));
			listMethodDefMD = new SimpleLazyList<MethodDefMD>(ts.MethodTable.Rows, rid2 => new MethodDefMD(this, rid2));
			listParamDefMD = new SimpleLazyList<ParamDefMD>(ts.ParamTable.Rows, rid2 => new ParamDefMD(this, rid2));
			listInterfaceImplMD = new SimpleLazyList2<InterfaceImplMD>(ts.InterfaceImplTable.Rows, (rid2, gpContext) => new InterfaceImplMD(this, rid2, gpContext));
			listMemberRefMD = new SimpleLazyList2<MemberRefMD>(ts.MemberRefTable.Rows, (rid2, gpContext) => new MemberRefMD(this, rid2, gpContext));
			listConstantMD = new SimpleLazyList<ConstantMD>(ts.ConstantTable.Rows, rid2 => new ConstantMD(this, rid2));
			listDeclSecurityMD = new SimpleLazyList<DeclSecurityMD>(ts.DeclSecurityTable.Rows, rid2 => new DeclSecurityMD(this, rid2));
			listClassLayoutMD = new SimpleLazyList<ClassLayoutMD>(ts.ClassLayoutTable.Rows, rid2 => new ClassLayoutMD(this, rid2));
			listStandAloneSigMD = new SimpleLazyList2<StandAloneSigMD>(ts.StandAloneSigTable.Rows, (rid2, gpContext) => new StandAloneSigMD(this, rid2, gpContext));
			listEventDefMD = new SimpleLazyList<EventDefMD>(ts.EventTable.Rows, rid2 => new EventDefMD(this, rid2));
			listPropertyDefMD = new SimpleLazyList<PropertyDefMD>(ts.PropertyTable.Rows, rid2 => new PropertyDefMD(this, rid2));
			listModuleRefMD = new SimpleLazyList<ModuleRefMD>(ts.ModuleRefTable.Rows, rid2 => new ModuleRefMD(this, rid2));
			listTypeSpecMD = new SimpleLazyList2<TypeSpecMD>(ts.TypeSpecTable.Rows, (rid2, gpContext) => TypeSpecMD.Create(this, rid2, gpContext));
			listImplMapMD = new SimpleLazyList<ImplMapMD>(ts.ImplMapTable.Rows, rid2 => new ImplMapMD(this, rid2));
			listAssemblyDefMD = new SimpleLazyList<AssemblyDefMD>(ts.AssemblyTable.Rows, rid2 => new AssemblyDefMD(this, rid2));
			listFileDefMD = new SimpleLazyList<FileDefMD>(ts.FileTable.Rows, rid2 => new FileDefMD(this, rid2));
			listAssemblyRefMD = new SimpleLazyList<AssemblyRefMD>(ts.AssemblyRefTable.Rows, rid2 => new AssemblyRefMD(this, rid2));
			listExportedTypeMD = new SimpleLazyList<ExportedTypeMD>(ts.ExportedTypeTable.Rows, rid2 => new ExportedTypeMD(this, rid2));
			listManifestResourceMD = new SimpleLazyList<ManifestResourceMD>(ts.ManifestResourceTable.Rows, rid2 => new ManifestResourceMD(this, rid2));
			listGenericParamMD = new SimpleLazyList<GenericParamMD>(ts.GenericParamTable.Rows, rid2 => new GenericParamMD(this, rid2));
			listMethodSpecMD = new SimpleLazyList2<MethodSpecMD>(ts.MethodSpecTable.Rows, (rid2, gpContext) => new MethodSpecMD(this, rid2, gpContext));
			listGenericParamConstraintMD = new SimpleLazyList2<GenericParamConstraintMD>(ts.GenericParamConstraintTable.Rows, (rid2, gpContext) => new GenericParamConstraintMD(this, rid2, gpContext));

			for (int i = 0; i < 64; i++) {
				var tbl = TablesStream.Get((Table)i);
				lastUsedRids[i] = tbl is null ? 0 : (int)tbl.Rows;
			}

			InitializeFromRawRow();
			location = metadata.PEImage.Filename ?? string.Empty;

			Kind = GetKind();
			Characteristics = Metadata.PEImage.ImageNTHeaders.FileHeader.Characteristics;
			DllCharacteristics = Metadata.PEImage.ImageNTHeaders.OptionalHeader.DllCharacteristics;
			RuntimeVersion = Metadata.VersionString;
			Machine = Metadata.PEImage.ImageNTHeaders.FileHeader.Machine;
			Cor20HeaderFlags = Metadata.ImageCor20Header.Flags;
			Cor20HeaderRuntimeVersion = unchecked((uint)(Metadata.ImageCor20Header.MajorRuntimeVersion << 16)) | Metadata.ImageCor20Header.MinorRuntimeVersion;
			TablesHeaderVersion = Metadata.TablesStream.Version;
			corLibTypes = new CorLibTypes(this, options.CorLibAssemblyRef ?? FindCorLibAssemblyRef() ?? CreateDefaultCorLibAssemblyRef());
		}

		/// <summary>
		/// <c>true</c> if it's a ReadyToRun file: it has IL code and native code that was compiled from it (crossgen2)
		/// </summary>
		internal bool IsReadyToRun {
			get {
				var header = Metadata.ImageCor20Header.ManagedNativeHeader;
				var peImage = Metadata.PEImage;
				if (header.VirtualAddress == 0 || header.Size < 4 || peImage.ToFileOffset(header.VirtualAddress) == 0)
					return false;
				var reader = peImage.CreateReader(header.VirtualAddress, 4);
				// "RTR\0"
				return reader.Length == 4 && reader.ReadUInt32() == 0x00525452;
			}
		}

		/// <summary>
		/// <c>true</c> if it's a ReadyToRun file with a flag that says that crossgen2 removed the IL code of methods it
		/// compiled to native code (<c>--strip-il-bodies</c>, only used with composite images). The native code is in the
		/// composite image, which is another file. Not all methods are changed, eg. generic methods still have their IL code,
		/// and it's possible that no method was changed. The code of a changed method is the two bytes <c>FE 24</c>, which
		/// isn't a valid instruction.
		/// </summary>
		public bool HasStrippedILBodies {
			get {
				var header = Metadata.ImageCor20Header.ManagedNativeHeader;
				if (!IsReadyToRun || header.Size < 12)
					return false;
				// READYTORUN_HEADER: Signature, MajorVersion, MinorVersion, Flags
				var reader = Metadata.PEImage.CreateReader(header.VirtualAddress, 12);
				if (reader.Length != 12)
					return false;
				reader.Position = 8;
				// READYTORUN_FLAG_STRIPPED_IL_BODIES
				return (reader.ReadUInt32() & 0x00000200) != 0;
			}
		}

		// Called once, after the constructor
		void InitializePdb(ModuleCreationOptions options) => LoadPdb(CreateSymbolReader(options));

		SymbolReader? CreateSymbolReader(ModuleCreationOptions options) {
			if (options.PdbFileOrData is not null) {
				var pdbFileName = options.PdbFileOrData as string;
				if (!String2.IsNullOrEmpty(pdbFileName)) {
					var symReader = SymbolReaderFactory.Create(options.PdbOptions, metadata, pdbFileName);
					if (symReader is not null)
						return symReader;
				}

				if (options.PdbFileOrData is byte[] pdbData)
					return SymbolReaderFactory.Create(options.PdbOptions, metadata, pdbData);

				if (options.PdbFileOrData is DataReaderFactory pdbStream)
					return SymbolReaderFactory.Create(options.PdbOptions, metadata, pdbStream);
			}

			if (options.TryToLoadPdbFromDisk)
				return SymbolReaderFactory.CreateFromAssemblyFile(options.PdbOptions, metadata, location ?? string.Empty);

			return null;
		}

		/// <summary>
		/// Loads symbols using <paramref name="symbolReader"/>
		/// </summary>
		/// <param name="symbolReader">PDB symbol reader. This module now owns it: it's disposed when the module is
		/// disposed, and also if this method throws (unless the module already uses it).</param>
		/// <remarks>Load the PDB before the method bodies are used: a body that was already read gets no debug info, and custom
		/// debug infos that were already used aren't read again.</remarks>
		public void LoadPdb(SymbolReader? symbolReader) {
			if (symbolReader is null)
				return;
			bool success = false;
			try {
				if (pdbState is not null)
					throw new InvalidOperationException("PDB file has already been initialized");

				PdbState newPdbState;
				try {
					newPdbState = new PdbState(symbolReader, this);
				}
				catch (Exception ex) when (ex is IOException || symbolReader.IsReadError(ex)) {
					// Corrupt PDB data, so continue without the PDB, as when the symbol reader can't be created
					return;
				}

				var orig = Interlocked.CompareExchange(ref pdbState, newPdbState, null);
				if (orig is not null)
					throw new InvalidOperationException("PDB file has already been initialized");
				success = true;
			}
			finally {
				// Nobody else can dispose a reader that was created by another LoadPdb() method, and the PDB file would
				// stay memory mapped. Don't dispose the reader of the current PdbState if the caller passed it in again.
				if (!success && pdbState?.IsReader(symbolReader) != true)
					symbolReader.Dispose();
			}
		}

		/// <summary>
		/// Loads symbols from a PDB file
		/// </summary>
		/// <param name="pdbFileName">PDB file name</param>
		/// <remarks>Load the PDB before the method bodies are used: a body that was already read gets no debug info, and custom
		/// debug infos that were already used aren't read again.</remarks>
		public void LoadPdb(string pdbFileName) =>
			LoadPdb(ModuleCreationOptions.DefaultPdbReaderOptions, pdbFileName);

		/// <summary>
		/// Loads symbols from a PDB file
		/// </summary>
		/// <param name="options">PDB reader options</param>
		/// <param name="pdbFileName">PDB file name</param>
		/// <remarks>Load the PDB before the method bodies are used: a body that was already read gets no debug info, and custom
		/// debug infos that were already used aren't read again.</remarks>
		public void LoadPdb(PdbReaderOptions options, string pdbFileName) =>
			LoadPdb(SymbolReaderFactory.Create(options, metadata, pdbFileName));

		/// <summary>
		/// Loads symbols from a byte array
		/// </summary>
		/// <param name="pdbData">PDB data</param>
		/// <remarks>Load the PDB before the method bodies are used: a body that was already read gets no debug info, and custom
		/// debug infos that were already used aren't read again.</remarks>
		public void LoadPdb(byte[] pdbData) =>
			LoadPdb(ModuleCreationOptions.DefaultPdbReaderOptions, pdbData);

		/// <summary>
		/// Loads symbols from a byte array
		/// </summary>
		/// <param name="options">PDB reader options</param>
		/// <param name="pdbData">PDB data</param>
		/// <remarks>Load the PDB before the method bodies are used: a body that was already read gets no debug info, and custom
		/// debug infos that were already used aren't read again.</remarks>
		public void LoadPdb(PdbReaderOptions options, byte[] pdbData) =>
			LoadPdb(SymbolReaderFactory.Create(options, metadata, pdbData));

		/// <summary>
		/// Loads symbols from a stream
		/// </summary>
		/// <param name="pdbStream">PDB file stream which is now owned by us</param>
		/// <remarks>Load the PDB before the method bodies are used: a body that was already read gets no debug info, and custom
		/// debug infos that were already used aren't read again.</remarks>
		public void LoadPdb(DataReaderFactory pdbStream) =>
			LoadPdb(ModuleCreationOptions.DefaultPdbReaderOptions, pdbStream);

		/// <summary>
		/// Loads symbols from a stream
		/// </summary>
		/// <param name="options">PDB reader options</param>
		/// <param name="pdbStream">PDB file stream which is now owned by us</param>
		/// <remarks>Load the PDB before the method bodies are used: a body that was already read gets no debug info, and custom
		/// debug infos that were already used aren't read again.</remarks>
		public void LoadPdb(PdbReaderOptions options, DataReaderFactory pdbStream) =>
			LoadPdb(SymbolReaderFactory.Create(options, metadata, pdbStream));

		/// <summary>
		/// Loads symbols if a PDB file is available
		/// </summary>
		/// <remarks>Load the PDB before the method bodies are used: a body that was already read gets no debug info, and custom
		/// debug infos that were already used aren't read again.</remarks>
		public void LoadPdb() =>
			LoadPdb(ModuleCreationOptions.DefaultPdbReaderOptions);

		/// <summary>
		/// Loads symbols if a PDB file is available
		/// </summary>
		/// <param name="options">PDB reader options</param>
		/// <remarks>Load the PDB before the method bodies are used: a body that was already read gets no debug info, and custom
		/// debug infos that were already used aren't read again.</remarks>
		public void LoadPdb(PdbReaderOptions options) =>
			LoadPdb(SymbolReaderFactory.CreateFromAssemblyFile(options, metadata, location ?? string.Empty));

		internal void InitializeCustomDebugInfos(MDToken token, GenericParamContext gpContext, IList<PdbCustomDebugInfo> result) {
			var ps = pdbState;
			if (ps is null)
				return;
			ps.InitializeCustomDebugInfos(token, gpContext, result);
		}

		/// <summary>
		/// Gets the kind of the file that was read
		/// </summary>
		internal ModuleKind GetKind() {
			if (TablesStream.AssemblyTable.Rows < 1)
				return ModuleKind.NetModule;

			var peImage = Metadata.PEImage;
			if ((peImage.ImageNTHeaders.FileHeader.Characteristics & Characteristics.Dll) != 0)
				return ModuleKind.Dll;

			return peImage.ImageNTHeaders.OptionalHeader.Subsystem switch {
				Subsystem.WindowsCui => ModuleKind.Console,
				_ => ModuleKind.Windows,
			};
		}

		static readonly Dictionary<string, int> preferredCorLibs = new(StringComparer.OrdinalIgnoreCase) {
			// .NET Framework
			{ "mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", 100 },
			{ "mscorlib, Version=2.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", 90 },
			{ "mscorlib, Version=1.0.5000.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", 60 },
			{ "mscorlib, Version=1.0.3300.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", 50 },

			// Silverlight
			{ "mscorlib, Version=5.0.5.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e", 80 },
			{ "mscorlib, Version=2.0.5.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e", 70 },

			// Zune
			{ "mscorlib, Version=3.5.0.0, Culture=neutral, PublicKeyToken=e92a8b81eba7ceb7", 60 },

			// Compact Framework
			{ "mscorlib, Version=3.5.0.0, Culture=neutral, PublicKeyToken=969db8053d3322ac", 60 },
			{ "mscorlib, Version=2.0.0.0, Culture=neutral, PublicKeyToken=969db8053d3322ac", 50 },
		};
		static readonly string[] corlibs = [
			"System.Private.CoreLib",
			"System.Runtime",
			"netstandard",
			"mscorlib",
		];

		/// <summary>
		/// Finds a mscorlib <see cref="AssemblyRef"/>
		/// </summary>
		/// <returns>An existing <see cref="AssemblyRef"/> instance or <c>null</c> if it wasn't found</returns>
		AssemblyRef? FindCorLibAssemblyRef() {
			var numAsmRefs = TablesStream.AssemblyRefTable.Rows;
			AssemblyRef? corLibAsmRef = null;

			int currentPriority = int.MinValue;
			for (uint i = 1; i <= numAsmRefs; i++) {
				var asmRef = ResolveAssemblyRef(i)!;
				if (!preferredCorLibs.TryGetValue(asmRef.FullName, out int priority))
					continue;
				if (priority > currentPriority) {
					currentPriority = priority;
					corLibAsmRef = asmRef;
				}
			}
			if (corLibAsmRef is not null)
				return corLibAsmRef;

			foreach (var corlib in corlibs) {
				for (uint i = 1; i <= numAsmRefs; i++) {
					var asmRef = ResolveAssemblyRef(i)!;
					if (!UTF8String.ToSystemStringOrEmpty(asmRef.Name).Equals(corlib, StringComparison.OrdinalIgnoreCase))
						continue;
					if (IsGreaterAssemblyRefVersion(corLibAsmRef, asmRef))
						corLibAsmRef = asmRef;
				}
				if (corLibAsmRef is not null)
					return corLibAsmRef;
			}

			// If we've loaded mscorlib itself, it won't have any AssemblyRefs to itself.
			var asm = Assembly;
			if (asm is not null && (asm.IsCorLib() || Find("System.Object", false) is not null)) {
				IsCoreLibraryModule = true;
				return UpdateRowId(new AssemblyRefUser(asm));
			}

			return corLibAsmRef;
		}

		/// <summary>
		/// Called when no corlib assembly reference was found
		/// </summary>
		/// <returns></returns>
		AssemblyRefUser CreateDefaultCorLibAssemblyRef() {
			if (IsClr40)
				return UpdateRowId(AssemblyRefUser.CreateMscorlibReferenceCLR40());
			if (IsClr20)
				return UpdateRowId(AssemblyRefUser.CreateMscorlibReferenceCLR20());
			if (IsClr11)
				return UpdateRowId(AssemblyRefUser.CreateMscorlibReferenceCLR11());
			if (IsClr10)
				return UpdateRowId(AssemblyRefUser.CreateMscorlibReferenceCLR10());
			return UpdateRowId(AssemblyRefUser.CreateMscorlibReferenceCLR40());
		}

		/// <summary>
		/// <c>true</c> if the module was disposed: nothing can be read from the metadata, but what has already been read
		/// can still be used
		/// </summary>
		internal bool IsDisposed => metadata is null;

		/// <inheritdoc/>
		protected override void Dispose(bool disposing) {
			// Call base first since it will dispose of all the resources, which will
			// eventually use metadata that we will dispose
			base.Dispose(disposing);
			if (disposing) {
				var md = metadata;
				md?.Dispose();
				metadata = null!;
			}
		}

		/// <summary>
		/// Resolves a token
		/// </summary>
		/// <param name="token">The metadata token</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A <see cref="IMDTokenProvider"/> or <c>null</c> if <paramref name="token"/> is invalid</returns>
		public override IMDTokenProvider? ResolveToken(uint token, GenericParamContext gpContext) {
			uint rid = MDToken.ToRID(token);
			return MDToken.ToTable(token) switch {
				Table.Module => ResolveModule(rid),
				Table.TypeRef => ResolveTypeRef(rid),
				Table.TypeDef => ResolveTypeDef(rid),
				Table.Field => ResolveField(rid),
				Table.Method => ResolveMethod(rid),
				Table.Param => ResolveParam(rid),
				Table.InterfaceImpl => ResolveInterfaceImpl(rid, gpContext),
				Table.MemberRef => ResolveMemberRef(rid, gpContext),
				Table.Constant => ResolveConstant(rid),
				Table.DeclSecurity => ResolveDeclSecurity(rid),
				Table.ClassLayout => ResolveClassLayout(rid),
				Table.StandAloneSig => ResolveStandAloneSig(rid, gpContext),
				Table.Event => ResolveEvent(rid),
				Table.Property => ResolveProperty(rid),
				Table.ModuleRef => ResolveModuleRef(rid),
				Table.TypeSpec => ResolveTypeSpec(rid, gpContext),
				Table.ImplMap => ResolveImplMap(rid),
				Table.Assembly => ResolveAssembly(rid),
				Table.AssemblyRef => ResolveAssemblyRef(rid),
				Table.File => ResolveFile(rid),
				Table.ExportedType => ResolveExportedType(rid),
				Table.ManifestResource => ResolveManifestResource(rid),
				Table.GenericParam => ResolveGenericParam(rid),
				Table.MethodSpec => ResolveMethodSpec(rid, gpContext),
				Table.GenericParamConstraint => ResolveGenericParamConstraint(rid, gpContext),
				_ => null,
			};
		}

		// The ResolveXxx(rid) methods: rid 0 wraps to uint.MaxValue, which isn't a valid index, so the list returns null

		/// <summary>
		/// Resolves a <see cref="ModuleDef"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="ModuleDef"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public ModuleDef? ResolveModule(uint rid) => listModuleDefMD[unchecked(rid - 1)];

		/// <summary>
		/// Resolves a <see cref="TypeRef"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="TypeRef"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public TypeRef? ResolveTypeRef(uint rid) => listTypeRefMD[unchecked(rid - 1)];

		/// <summary>
		/// Resolves a <see cref="TypeDef"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="TypeDef"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public TypeDef? ResolveTypeDef(uint rid) => listTypeDefMD[unchecked(rid - 1)];

		/// <summary>
		/// <c>true</c> if <see cref="ModuleDef.Types"/> has as many types as the module's metadata has non-nested
		/// types. <see cref="FindTypeDefFast(TypeRef, AssemblyDef)"/> only knows the types in the metadata, and if
		/// code added a type with the name of one of them, the normal search returns the added type (the last
		/// one). Not detected: a type that was added as a nested type, a renamed type, and a top-level type that
		/// was added after another one was removed (the count doesn't change).
		/// </summary>
		internal bool HasOriginalTopLevelTypeCount => Types.Count == Metadata.GetNonNestedClassRidList().Count;

		/// <summary>
		/// Finds a type without checking all types in the module. Only types that can be reached from one of
		/// this module's original non-nested types are found, so <c>null</c> doesn't mean that the type doesn't
		/// exist: the caller must then do a normal (slow) search. If there are no types with duplicate names, the
		/// returned type is the same type <see cref="AssemblyDef.Find(TypeRef)"/> returns. If the assembly's
		/// manifest module has an ExportedType row with the type's name, nothing is found:
		/// <see cref="AssemblyDef.Find(TypeRef)"/> checks the rows first, and eg. a forwarder with the type's name
		/// means that the assembly doesn't have the type.
		/// </summary>
		/// <param name="typeRef">The type to find</param>
		/// <param name="assembly">The non-nested type must be in this assembly, or if it's <c>null</c>, in this module</param>
		/// <returns>The type or <c>null</c> if it wasn't found</returns>
		internal TypeDef? FindTypeDefFast(TypeRef? typeRef, AssemblyDef? assembly) {
			if (typeRef is null)
				return null;
			// Only the rows are checked (not all types), so a module with forwarders and many types is still fast
			if (assembly?.ManifestModule is ModuleDef manifestModule && HasExportedTypeWithName(manifestModule, typeRef))
				return null;

			if (TypeDefFinder.GetTypeRefAndEnclosingTypes(typeRef) is not TypeRef[] typeRefs)
				return null;
			var index = GetNonNestedTypeDefNameIndex();

			var comparer = new SigComparer(TypeDefFinder.TypeComparerOptions);
			var nonNestedTypeRef = typeRefs[0];
			uint rid = 0;
			TypeDef? last = null;
			while ((rid = index.GetNext(nonNestedTypeRef.Namespace, nonNestedTypeRef.Name, rid)) != 0) {
				// The index uses the names in the metadata and only their hash, and the type could've been
				// renamed, moved or removed since the module was loaded
				var td = ResolveTypeDef(rid);
				if (td is null || td.DeclaringType is not null)
					continue;
				var tdModule = td.Module;
				if (tdModule is null)
					continue;
				if (assembly is not null ? tdModule.Assembly != assembly : tdModule != this)
					continue;
				if (!comparer.Equals(td, nonNestedTypeRef))
					continue;
				var result = typeRefs.Length == 1 ? td : TypeDefFinder.FindLastType(ref comparer, td.NestedTypes, typeRefs, 1);
				if (result is not null)
					last = result;
			}
			return last;
		}

		/// <summary>
		/// The name the module's assembly had when the module was loaded, or <c>null</c> if it's not known
		/// </summary>
		internal AssemblyDef? OriginalAssembly => ((ResolveAssembly(1) ?? Assembly) as AssemblyDefMD)?.OriginalAssembly;

		/// <summary>
		/// Finds the type that had the name when the module was loaded. The names in the metadata are used, so it's also
		/// found if it has been renamed, moved or removed (<see cref="TypeDef.Module"/> is then <c>null</c>) since then.
		/// Types that were added aren't found. If the file of the assembly's manifest module has an ExportedType row with the
		/// type's name and the type isn't in this module, nothing is found, see <see cref="FindTypeDefFast(TypeRef, AssemblyDef)"/>.
		/// </summary>
		/// <param name="typeRef">The type to find. Its assembly is ignored.</param>
		/// <returns>The type or <c>null</c> if it wasn't found</returns>
		internal TypeDef? FindOriginalTypeDef(TypeRef typeRef) {
			if (TypeDefFinder.GetTypeRefAndEnclosingTypes(typeRef) is not TypeRef[] typeRefs)
				return null;
			var manifestModule = ResolveAssembly(1) is not null ? this : Assembly?.ManifestModule as ModuleDefMD;
			uint exportedTypeRid = manifestModule?.FindOriginalExportedType(typeRefs) ?? 0;
			if (exportedTypeRid != 0) {
				// Every public type of a netmodule has a row in the manifest module. If it's the file of this module, the row has the
				// token of this module's type, see AssemblyDef.FindTypeInFile().
				if (manifestModule == this || !manifestModule!.TablesStream.TryReadExportedTypeRow(exportedTypeRid, out var row) || !IsTypeOfThisModule(manifestModule, exportedTypeRid))
					return null;
				if (row.TypeDefId != 0)
					return MDToken.ToTable(row.TypeDefId) == Table.TypeDef ? ResolveTypeDef(MDToken.ToRID(row.TypeDefId)) : null;
			}
			if (originalTypeDefIndex is null)
				Interlocked.CompareExchange(ref originalTypeDefIndex, OriginalTypeNameIndex.CreateTypeDefIndex(this), null);
			return ResolveTypeDef(originalTypeDefIndex.Find(typeRefs));
		}
		OriginalTypeNameIndex? originalTypeDefIndex;
		OriginalTypeNameIndex? originalExportedTypeIndex;

		// true if an ExportedType row of the manifest module (or its enclosing type's row) has the File row of this module
		bool IsTypeOfThisModule(ModuleDefMD manifestModule, uint rid) {
			for (int i = 0; i < 100 && manifestModule.TablesStream.TryReadExportedTypeRow(rid, out var row); i++) {
				if (!CodedToken.Implementation.Decode(row.Implementation, out MDToken token))
					return false;
				if (token.Table == Table.File)
					return Assembly?.FindModule(manifestModule.ResolveFile(token.Rid)) == this;
				if (token.Table != Table.ExportedType)
					return false;
				rid = token.Rid;
			}
			return false;
		}

		uint FindOriginalExportedType(TypeRef[] typeRefs) {
			if (TablesStream.ExportedTypeTable.Rows == 0)
				return 0;
			if (originalExportedTypeIndex is null)
				Interlocked.CompareExchange(ref originalExportedTypeIndex, OriginalTypeNameIndex.CreateExportedTypeIndex(this), null);
			return originalExportedTypeIndex.Find(typeRefs);
		}

		/// <summary>
		/// <c>true</c> if a type had the name of <paramref name="typeRef"/> when the module was loaded. The enclosing types
		/// aren't checked.
		/// </summary>
		internal bool HasOriginalName(uint rid, TypeRef typeRef) =>
			TablesStream.TryReadTypeDefRow(rid, out var row) &&
			UTF8String.Equals(StringsStream.ReadNoNull(row.Name), UTF8String.EmptyIfNull(typeRef.Name)) &&
			UTF8String.Equals(StringsStream.ReadNoNull(row.Namespace), UTF8String.EmptyIfNull(typeRef.Namespace));

		// true if a row of the module's ExportedType table has the type's name (any row: the caller then does the
		// normal search, which knows which rows are used)
		static bool HasExportedTypeWithName(ModuleDef manifestModule, TypeRef typeRef) =>
			manifestModule.HasExportedTypes && Resolver.FindExportedTypeRow([manifestModule], typeRef, out _) is not null;

		NonNestedTypeDefNameIndex GetNonNestedTypeDefNameIndex() {
			if (nonNestedTypeDefNameIndex is null)
				Interlocked.CompareExchange(ref nonNestedTypeDefNameIndex, new NonNestedTypeDefNameIndex(this), null);
			return nonNestedTypeDefNameIndex;
		}
		NonNestedTypeDefNameIndex? nonNestedTypeDefNameIndex;

		sealed class NonNestedTypeDefNameIndex {
			// Hash of the name -> first rid with that hash
			readonly Dictionary<int, uint> firstRid;
			// rid -> next rid with the same hash or 0. null if all hashes are unique.
			readonly uint[]? nextRid;

			public NonNestedTypeDefNameIndex(ModuleDefMD module) {
				var tablesStream = module.TablesStream;
				var stringsStream = module.StringsStream;
				uint rows = tablesStream.TypeDefTable.Rows;

				// The same types as ModuleDef.Types: no nested types and no deleted types. The rids are sorted.
				var nonNestedRids = module.Metadata.GetNonNestedClassRidList();
				firstRid = new(nonNestedRids.Count);
				// Add them in reverse order so the rows with the same hash are returned in rid order
				for (int i = nonNestedRids.Count - 1; i >= 0; i--) {
					uint rid = nonNestedRids[i];
					if (!tablesStream.TryReadTypeDefRow(rid, out var row))
						continue;
					int hash = GetHashCode(stringsStream.ReadNoNull(row.Namespace), stringsStream.ReadNoNull(row.Name));
					if (firstRid.TryGetValue(hash, out uint next)) {
						nextRid ??= new uint[rows + 1];
						nextRid[rid] = next;
					}
					firstRid[hash] = rid;
				}
			}

			// A null name is the same as an empty name, see SigComparer
			static int GetHashCode(UTF8String @namespace, UTF8String name) =>
				unchecked(UTF8String.GetHashCode(@namespace) * 31 + UTF8String.GetHashCode(name));

			/// <summary>
			/// Gets the next non-nested <c>TypeDef</c> row with the same name hash
			/// </summary>
			/// <param name="namespace">Namespace</param>
			/// <param name="name">Name</param>
			/// <param name="prevRid">0 to get the first row, else the previously returned rid</param>
			/// <returns>The rid or 0 if there are no more rows</returns>
			public uint GetNext(UTF8String @namespace, UTF8String name, uint prevRid) {
				if (prevRid == 0)
					return firstRid.TryGetValue(GetHashCode(@namespace, name), out uint rid) ? rid : 0;
				return nextRid is not null && prevRid < (uint)nextRid.Length ? nextRid[prevRid] : 0;
			}
		}

		/// <summary>
		/// Resolves a <see cref="FieldDef"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="FieldDef"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public FieldDef? ResolveField(uint rid) => listFieldDefMD[unchecked(rid - 1)];

		/// <summary>
		/// Resolves a <see cref="MethodDef"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="MethodDef"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public MethodDef? ResolveMethod(uint rid) => listMethodDefMD[unchecked(rid - 1)];

		/// <summary>
		/// Resolves a <see cref="ParamDef"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="ParamDef"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public ParamDef? ResolveParam(uint rid) => listParamDefMD[unchecked(rid - 1)];

		/// <summary>
		/// Resolves an <see cref="InterfaceImpl"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="InterfaceImpl"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public InterfaceImpl? ResolveInterfaceImpl(uint rid) => listInterfaceImplMD[unchecked(rid - 1), new GenericParamContext()];

		/// <summary>
		/// Resolves an <see cref="InterfaceImpl"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A <see cref="InterfaceImpl"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public InterfaceImpl? ResolveInterfaceImpl(uint rid, GenericParamContext gpContext) => listInterfaceImplMD[unchecked(rid - 1), gpContext];

		/// <summary>
		/// Resolves a <see cref="MemberRef"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="MemberRef"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public MemberRef? ResolveMemberRef(uint rid) => listMemberRefMD[unchecked(rid - 1), new GenericParamContext()];

		/// <summary>
		/// Resolves a <see cref="MemberRef"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A <see cref="MemberRef"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public MemberRef? ResolveMemberRef(uint rid, GenericParamContext gpContext) => listMemberRefMD[unchecked(rid - 1), gpContext];

		/// <summary>
		/// Resolves a <see cref="Constant"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="Constant"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public Constant? ResolveConstant(uint rid) => listConstantMD[unchecked(rid - 1)];

		/// <summary>
		/// Resolves a <see cref="DeclSecurity"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="DeclSecurity"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public DeclSecurity? ResolveDeclSecurity(uint rid) => listDeclSecurityMD[unchecked(rid - 1)];

		/// <summary>
		/// Resolves a <see cref="ClassLayout"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="ClassLayout"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public ClassLayout? ResolveClassLayout(uint rid) => listClassLayoutMD[unchecked(rid - 1)];

		/// <summary>
		/// Resolves a <see cref="StandAloneSig"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="StandAloneSig"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public StandAloneSig? ResolveStandAloneSig(uint rid) => listStandAloneSigMD[unchecked(rid - 1), new GenericParamContext()];

		/// <summary>
		/// Resolves a <see cref="StandAloneSig"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A <see cref="StandAloneSig"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public StandAloneSig? ResolveStandAloneSig(uint rid, GenericParamContext gpContext) => listStandAloneSigMD[unchecked(rid - 1), gpContext];

		/// <summary>
		/// Resolves an <see cref="EventDef"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="EventDef"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public EventDef? ResolveEvent(uint rid) => listEventDefMD[unchecked(rid - 1)];

		/// <summary>
		/// Resolves a <see cref="PropertyDef"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="PropertyDef"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public PropertyDef? ResolveProperty(uint rid) => listPropertyDefMD[unchecked(rid - 1)];

		/// <summary>
		/// Resolves a <see cref="ModuleRef"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="ModuleRef"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public ModuleRef? ResolveModuleRef(uint rid) => listModuleRefMD[unchecked(rid - 1)];

		/// <summary>
		/// Resolves a <see cref="TypeSpec"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="TypeSpec"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public TypeSpec? ResolveTypeSpec(uint rid) => ResolveTypeSpec(rid, new GenericParamContext());

		/// <summary>
		/// Resolves a <see cref="TypeSpec"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A <see cref="TypeSpec"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public TypeSpec? ResolveTypeSpec(uint rid, GenericParamContext gpContext) => listTypeSpecMD[unchecked(rid - 1), gpContext];

		/// <summary>
		/// Resolves an <see cref="ImplMap"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="ImplMap"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public ImplMap? ResolveImplMap(uint rid) => listImplMapMD[unchecked(rid - 1)];

		/// <summary>
		/// Resolves an <see cref="AssemblyDef"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="AssemblyDef"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public AssemblyDef? ResolveAssembly(uint rid) => listAssemblyDefMD[unchecked(rid - 1)];

		/// <summary>
		/// Resolves an <see cref="AssemblyRef"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="AssemblyRef"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public AssemblyRef? ResolveAssemblyRef(uint rid) => listAssemblyRefMD[unchecked(rid - 1)];

		/// <summary>
		/// Resolves a <see cref="FileDef"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="FileDef"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public FileDef? ResolveFile(uint rid) => listFileDefMD[unchecked(rid - 1)];

		/// <summary>
		/// Resolves an <see cref="ExportedType"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="ExportedType"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public ExportedType? ResolveExportedType(uint rid) => listExportedTypeMD[unchecked(rid - 1)];

		/// <summary>
		/// Resolves a <see cref="ManifestResource"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="ManifestResource"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public ManifestResource? ResolveManifestResource(uint rid) => listManifestResourceMD[unchecked(rid - 1)];

		/// <summary>
		/// Resolves a <see cref="GenericParam"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="GenericParam"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public GenericParam? ResolveGenericParam(uint rid) => listGenericParamMD[unchecked(rid - 1)];

		/// <summary>
		/// Resolves a <see cref="MethodSpec"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="MethodSpec"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public MethodSpec? ResolveMethodSpec(uint rid) => listMethodSpecMD[unchecked(rid - 1), new GenericParamContext()];

		/// <summary>
		/// Resolves a <see cref="MethodSpec"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A <see cref="MethodSpec"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public MethodSpec? ResolveMethodSpec(uint rid, GenericParamContext gpContext) => listMethodSpecMD[unchecked(rid - 1), gpContext];

		/// <summary>
		/// Resolves a <see cref="GenericParamConstraint"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <returns>A <see cref="GenericParamConstraint"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public GenericParamConstraint? ResolveGenericParamConstraint(uint rid) => listGenericParamConstraintMD[unchecked(rid - 1), new GenericParamContext()];

		/// <summary>
		/// Resolves a <see cref="GenericParamConstraint"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A <see cref="GenericParamConstraint"/> instance or <c>null</c> if <paramref name="rid"/> is invalid</returns>
		public GenericParamConstraint? ResolveGenericParamConstraint(uint rid, GenericParamContext gpContext) => listGenericParamConstraintMD[unchecked(rid - 1), gpContext];

		/// <summary>
		/// Resolves a <see cref="ITypeDefOrRef"/>
		/// </summary>
		/// <param name="codedToken">A <c>TypeDefOrRef</c> coded token</param>
		/// <returns>A <see cref="ITypeDefOrRef"/> or <c>null</c> if <paramref name="codedToken"/> is invalid</returns>
		public ITypeDefOrRef? ResolveTypeDefOrRef(uint codedToken) => ResolveTypeDefOrRef(codedToken, new GenericParamContext());

		/// <summary>
		/// Resolves a <see cref="ITypeDefOrRef"/>
		/// </summary>
		/// <param name="codedToken">A <c>TypeDefOrRef</c> coded token</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A <see cref="ITypeDefOrRef"/> or <c>null</c> if <paramref name="codedToken"/> is invalid</returns>
		public ITypeDefOrRef? ResolveTypeDefOrRef(uint codedToken, GenericParamContext gpContext) {
			if (!CodedToken.TypeDefOrRef.Decode(codedToken, out uint token))
				return null;
			uint rid = MDToken.ToRID(token);
			return MDToken.ToTable(token) switch {
				Table.TypeDef => ResolveTypeDef(rid),
				Table.TypeRef => ResolveTypeRef(rid),
				Table.TypeSpec => ResolveTypeSpec(rid, gpContext),
				_ => null,
			};
		}

		/// <summary>
		/// Resolves a <see cref="IHasConstant"/>
		/// </summary>
		/// <param name="codedToken">A <c>HasConstant</c> coded token</param>
		/// <returns>A <see cref="IHasConstant"/> or <c>null</c> if <paramref name="codedToken"/> is invalid</returns>
		public IHasConstant? ResolveHasConstant(uint codedToken) {
			if (!CodedToken.HasConstant.Decode(codedToken, out uint token))
				return null;
			uint rid = MDToken.ToRID(token);
			return MDToken.ToTable(token) switch {
				Table.Field => ResolveField(rid),
				Table.Param => ResolveParam(rid),
				Table.Property => ResolveProperty(rid),
				_ => null,
			};
		}

		/// <summary>
		/// Resolves a <see cref="IHasCustomAttribute"/>
		/// </summary>
		/// <param name="codedToken">A <c>HasCustomAttribute</c> coded token</param>
		/// <returns>A <see cref="IHasCustomAttribute"/> or <c>null</c> if <paramref name="codedToken"/> is invalid</returns>
		public IHasCustomAttribute? ResolveHasCustomAttribute(uint codedToken) => ResolveHasCustomAttribute(codedToken, new GenericParamContext());

		/// <summary>
		/// Resolves a <see cref="IHasCustomAttribute"/>
		/// </summary>
		/// <param name="codedToken">A <c>HasCustomAttribute</c> coded token</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A <see cref="IHasCustomAttribute"/> or <c>null</c> if <paramref name="codedToken"/> is invalid</returns>
		public IHasCustomAttribute? ResolveHasCustomAttribute(uint codedToken, GenericParamContext gpContext) {
			if (!CodedToken.HasCustomAttribute.Decode(codedToken, out uint token))
				return null;
			uint rid = MDToken.ToRID(token);
			return MDToken.ToTable(token) switch {
				Table.Method => ResolveMethod(rid),
				Table.Field => ResolveField(rid),
				Table.TypeRef => ResolveTypeRef(rid),
				Table.TypeDef => ResolveTypeDef(rid),
				Table.Param => ResolveParam(rid),
				Table.InterfaceImpl => ResolveInterfaceImpl(rid, gpContext),
				Table.MemberRef => ResolveMemberRef(rid, gpContext),
				Table.Module => ResolveModule(rid),
				Table.DeclSecurity => ResolveDeclSecurity(rid),
				Table.Property => ResolveProperty(rid),
				Table.Event => ResolveEvent(rid),
				Table.StandAloneSig => ResolveStandAloneSig(rid, gpContext),
				Table.ModuleRef => ResolveModuleRef(rid),
				Table.TypeSpec => ResolveTypeSpec(rid, gpContext),
				Table.Assembly => ResolveAssembly(rid),
				Table.AssemblyRef => ResolveAssemblyRef(rid),
				Table.File => ResolveFile(rid),
				Table.ExportedType => ResolveExportedType(rid),
				Table.ManifestResource => ResolveManifestResource(rid),
				Table.GenericParam => ResolveGenericParam(rid),
				Table.MethodSpec => ResolveMethodSpec(rid, gpContext),
				Table.GenericParamConstraint => ResolveGenericParamConstraint(rid, gpContext),
				_ => null,
			};
		}

		/// <summary>
		/// Resolves a <see cref="IHasFieldMarshal"/>
		/// </summary>
		/// <param name="codedToken">A <c>HasFieldMarshal</c> coded token</param>
		/// <returns>A <see cref="IHasFieldMarshal"/> or <c>null</c> if <paramref name="codedToken"/> is invalid</returns>
		public IHasFieldMarshal? ResolveHasFieldMarshal(uint codedToken) {
			if (!CodedToken.HasFieldMarshal.Decode(codedToken, out uint token))
				return null;
			uint rid = MDToken.ToRID(token);
			return MDToken.ToTable(token) switch {
				Table.Field => ResolveField(rid),
				Table.Param => ResolveParam(rid),
				_ => null,
			};
		}

		/// <summary>
		/// Resolves a <see cref="IHasDeclSecurity"/>
		/// </summary>
		/// <param name="codedToken">A <c>HasDeclSecurity</c> coded token</param>
		/// <returns>A <see cref="IHasDeclSecurity"/> or <c>null</c> if <paramref name="codedToken"/> is invalid</returns>
		public IHasDeclSecurity? ResolveHasDeclSecurity(uint codedToken) {
			if (!CodedToken.HasDeclSecurity.Decode(codedToken, out uint token))
				return null;
			uint rid = MDToken.ToRID(token);
			return MDToken.ToTable(token) switch {
				Table.TypeDef => ResolveTypeDef(rid),
				Table.Method => ResolveMethod(rid),
				Table.Assembly => ResolveAssembly(rid),
				_ => null,
			};
		}

		/// <summary>
		/// Resolves a <see cref="IMemberRefParent"/>
		/// </summary>
		/// <param name="codedToken">A <c>MemberRefParent</c> coded token</param>
		/// <returns>A <see cref="IMemberRefParent"/> or <c>null</c> if <paramref name="codedToken"/> is invalid</returns>
		public IMemberRefParent? ResolveMemberRefParent(uint codedToken) => ResolveMemberRefParent(codedToken, new GenericParamContext());

		/// <summary>
		/// Resolves a <see cref="IMemberRefParent"/>
		/// </summary>
		/// <param name="codedToken">A <c>MemberRefParent</c> coded token</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A <see cref="IMemberRefParent"/> or <c>null</c> if <paramref name="codedToken"/> is invalid</returns>
		public IMemberRefParent? ResolveMemberRefParent(uint codedToken, GenericParamContext gpContext) {
			if (!CodedToken.MemberRefParent.Decode(codedToken, out uint token))
				return null;
			uint rid = MDToken.ToRID(token);
			return MDToken.ToTable(token) switch {
				Table.TypeDef => ResolveTypeDef(rid),
				Table.TypeRef => ResolveTypeRef(rid),
				Table.ModuleRef => ResolveModuleRef(rid),
				Table.Method => ResolveMethod(rid),
				Table.TypeSpec => ResolveTypeSpec(rid, gpContext),
				_ => null,
			};
		}

		/// <summary>
		/// Resolves a <see cref="IHasSemantic"/>
		/// </summary>
		/// <param name="codedToken">A <c>HasSemantic</c> coded token</param>
		/// <returns>A <see cref="IHasSemantic"/> or <c>null</c> if <paramref name="codedToken"/> is invalid</returns>
		public IHasSemantic? ResolveHasSemantic(uint codedToken) {
			if (!CodedToken.HasSemantic.Decode(codedToken, out uint token))
				return null;
			uint rid = MDToken.ToRID(token);
			return MDToken.ToTable(token) switch {
				Table.Event => ResolveEvent(rid),
				Table.Property => ResolveProperty(rid),
				_ => null,
			};
		}

		/// <summary>
		/// Resolves a <see cref="IMethodDefOrRef"/>
		/// </summary>
		/// <param name="codedToken">A <c>MethodDefOrRef</c> coded token</param>
		/// <returns>A <see cref="IMethodDefOrRef"/> or <c>null</c> if <paramref name="codedToken"/> is invalid</returns>
		public IMethodDefOrRef? ResolveMethodDefOrRef(uint codedToken) => ResolveMethodDefOrRef(codedToken, new GenericParamContext());

		/// <summary>
		/// Resolves a <see cref="IMethodDefOrRef"/>
		/// </summary>
		/// <param name="codedToken">A <c>MethodDefOrRef</c> coded token</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A <see cref="IMethodDefOrRef"/> or <c>null</c> if <paramref name="codedToken"/> is invalid</returns>
		public IMethodDefOrRef? ResolveMethodDefOrRef(uint codedToken, GenericParamContext gpContext) {
			if (!CodedToken.MethodDefOrRef.Decode(codedToken, out uint token))
				return null;
			uint rid = MDToken.ToRID(token);
			return MDToken.ToTable(token) switch {
				Table.Method => ResolveMethod(rid),
				Table.MemberRef => ResolveMemberRef(rid, gpContext),
				_ => null,
			};
		}

		/// <summary>
		/// Resolves a <see cref="IMemberForwarded"/>
		/// </summary>
		/// <param name="codedToken">A <c>MemberForwarded</c> coded token</param>
		/// <returns>A <see cref="IMemberForwarded"/> or <c>null</c> if <paramref name="codedToken"/> is invalid</returns>
		public IMemberForwarded? ResolveMemberForwarded(uint codedToken) {
			if (!CodedToken.MemberForwarded.Decode(codedToken, out uint token))
				return null;
			uint rid = MDToken.ToRID(token);
			return MDToken.ToTable(token) switch {
				Table.Field => ResolveField(rid),
				Table.Method => ResolveMethod(rid),
				_ => null,
			};
		}

		/// <summary>
		/// Resolves an <see cref="IImplementation"/>
		/// </summary>
		/// <param name="codedToken">An <c>Implementation</c> coded token</param>
		/// <returns>A <see cref="IImplementation"/> or <c>null</c> if <paramref name="codedToken"/> is invalid</returns>
		public IImplementation? ResolveImplementation(uint codedToken) {
			if (!CodedToken.Implementation.Decode(codedToken, out uint token))
				return null;
			uint rid = MDToken.ToRID(token);
			return MDToken.ToTable(token) switch {
				Table.File => ResolveFile(rid),
				Table.AssemblyRef => ResolveAssemblyRef(rid),
				Table.ExportedType => ResolveExportedType(rid),
				_ => null,
			};
		}

		/// <summary>
		/// Resolves a <see cref="ICustomAttributeType"/>
		/// </summary>
		/// <param name="codedToken">A <c>CustomAttributeType</c> coded token</param>
		/// <returns>A <see cref="ICustomAttributeType"/> or <c>null</c> if <paramref name="codedToken"/> is invalid</returns>
		public ICustomAttributeType? ResolveCustomAttributeType(uint codedToken) => ResolveCustomAttributeType(codedToken, new GenericParamContext());

		/// <summary>
		/// Resolves a <see cref="ICustomAttributeType"/>
		/// </summary>
		/// <param name="codedToken">A <c>CustomAttributeType</c> coded token</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A <see cref="ICustomAttributeType"/> or <c>null</c> if <paramref name="codedToken"/> is invalid</returns>
		public ICustomAttributeType? ResolveCustomAttributeType(uint codedToken, GenericParamContext gpContext) {
			if (!CodedToken.CustomAttributeType.Decode(codedToken, out uint token))
				return null;
			uint rid = MDToken.ToRID(token);
			return MDToken.ToTable(token) switch {
				Table.Method => ResolveMethod(rid),
				Table.MemberRef => ResolveMemberRef(rid, gpContext),
				_ => null,
			};
		}

		/// <summary>
		/// Resolves a <see cref="IResolutionScope"/>
		/// </summary>
		/// <param name="codedToken">A <c>ResolutionScope</c> coded token</param>
		/// <returns>A <see cref="IResolutionScope"/> or <c>null</c> if <paramref name="codedToken"/> is invalid</returns>
		public IResolutionScope? ResolveResolutionScope(uint codedToken) {
			if (!CodedToken.ResolutionScope.Decode(codedToken, out uint token))
				return null;
			uint rid = MDToken.ToRID(token);
			return MDToken.ToTable(token) switch {
				// The runtimes search this module, any Module row can be the scope.
				// See coreclr: vm/assembly.cpp / Assembly::FindModuleByTypeRef()
				Table.Module => ResolveModule(rid) is null ? null : this,
				Table.ModuleRef => ResolveModuleRef(rid),
				Table.AssemblyRef => ResolveAssemblyRef(rid),
				Table.TypeRef => ResolveTypeRef(rid),
				_ => null,
			};
		}

		/// <summary>
		/// Resolves a <see cref="ITypeOrMethodDef"/>
		/// </summary>
		/// <param name="codedToken">A <c>TypeOrMethodDef</c>> coded token</param>
		/// <returns>A <see cref="ITypeOrMethodDef"/> or <c>null</c> if <paramref name="codedToken"/> is invalid</returns>
		public ITypeOrMethodDef? ResolveTypeOrMethodDef(uint codedToken) {
			if (!CodedToken.TypeOrMethodDef.Decode(codedToken, out uint token))
				return null;
			uint rid = MDToken.ToRID(token);
			return MDToken.ToTable(token) switch {
				Table.TypeDef => ResolveTypeDef(rid),
				Table.Method => ResolveMethod(rid),
				_ => null,
			};
		}

		/// <summary>
		/// Reads a signature from the #Blob stream
		/// </summary>
		/// <param name="sig">#Blob stream offset of signature</param>
		/// <returns>A new <see cref="CallingConventionSig"/> instance or <c>null</c> if
		/// <paramref name="sig"/> is invalid.</returns>
		public CallingConventionSig? ReadSignature(uint sig) => SignatureReader.ReadSig(this, sig, new GenericParamContext());

		/// <summary>
		/// Reads a signature from the #Blob stream
		/// </summary>
		/// <param name="sig">#Blob stream offset of signature</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="CallingConventionSig"/> instance or <c>null</c> if
		/// <paramref name="sig"/> is invalid.</returns>
		public CallingConventionSig? ReadSignature(uint sig, GenericParamContext gpContext) => SignatureReader.ReadSig(this, sig, gpContext);

		/// <summary>
		/// Reads a type signature from the #Blob stream
		/// </summary>
		/// <param name="sig">#Blob stream offset of signature</param>
		/// <returns>A new <see cref="TypeSig"/> instance or the invalid type (see <see cref="TypeSig.IsInvalid"/>) if
		/// <paramref name="sig"/> is invalid.</returns>
		public TypeSig ReadTypeSignature(uint sig) => SignatureReader.ReadTypeSig(this, sig, new GenericParamContext());

		/// <summary>
		/// Reads a type signature from the #Blob stream
		/// </summary>
		/// <param name="sig">#Blob stream offset of signature</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="TypeSig"/> instance or the invalid type (see <see cref="TypeSig.IsInvalid"/>) if
		/// <paramref name="sig"/> is invalid.</returns>
		public TypeSig ReadTypeSignature(uint sig, GenericParamContext gpContext) => SignatureReader.ReadTypeSig(this, sig, gpContext);

		/// <summary>
		/// Reads a type signature from the #Blob stream
		/// </summary>
		/// <param name="sig">#Blob stream offset of signature</param>
		/// <param name="extraData">If there's any extra data after the signature, it's saved
		/// here, else this will be <c>null</c></param>
		/// <returns>A new <see cref="TypeSig"/> instance or the invalid type (see <see cref="TypeSig.IsInvalid"/>) if
		/// <paramref name="sig"/> is invalid.</returns>
		public TypeSig ReadTypeSignature(uint sig, out byte[]? extraData) => SignatureReader.ReadTypeSig(this, sig, new GenericParamContext(), out extraData);

		/// <summary>
		/// Reads a type signature from the #Blob stream
		/// </summary>
		/// <param name="sig">#Blob stream offset of signature</param>
		/// <param name="extraData">If there's any extra data after the signature, it's saved
		/// here, else this will be <c>null</c></param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="TypeSig"/> instance or the invalid type (see <see cref="TypeSig.IsInvalid"/>) if
		/// <paramref name="sig"/> is invalid.</returns>
		public TypeSig ReadTypeSignature(uint sig, GenericParamContext gpContext, out byte[]? extraData) => SignatureReader.ReadTypeSig(this, sig, gpContext, out extraData);

		/// <summary>
		/// Reads a <see cref="MarshalType"/> from the blob
		/// </summary>
		/// <param name="table">Table of owner</param>
		/// <param name="rid">Row ID of owner</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="MarshalType"/> instance or <c>null</c> if there's no field
		/// marshal for this owner.</returns>
		internal MarshalType? ReadMarshalType(Table table, uint rid, GenericParamContext gpContext) {
			if (!TablesStream.TryReadFieldMarshalRow(Metadata.GetFieldMarshalRid(table, rid), out var row))
				return null;
			return MarshalBlobReader.Read(this, row.NativeType, gpContext);
		}

		/// <summary>
		/// Reads a CIL method body
		/// </summary>
		/// <param name="parameters">Method parameters</param>
		/// <param name="rva">RVA</param>
		/// <returns>A new <see cref="CilBody"/> instance. It's empty if RVA is invalid (eg. 0 or
		/// it doesn't point to a CIL method body)</returns>
		public CilBody ReadCilBody(IList<Parameter> parameters, RVA rva) => ReadCilBody(parameters, rva, new GenericParamContext());

		/// <summary>
		/// Reads a CIL method body
		/// </summary>
		/// <param name="parameters">Method parameters</param>
		/// <param name="rva">RVA</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="CilBody"/> instance. It's empty if RVA is invalid (eg. 0 or
		/// it doesn't point to a CIL method body)</returns>
		public CilBody ReadCilBody(IList<Parameter> parameters, RVA rva, GenericParamContext gpContext) => ReadCilBody(parameters, rva, gpContext, isOriginalBody: false);

		// isOriginalBody: see MethodBodyReader.IsOriginalBody
		CilBody ReadCilBody(IList<Parameter> parameters, RVA rva, GenericParamContext gpContext, bool isOriginalBody) {
			if (rva == 0)
				return new CilBody();

			// Create a full stream so position will be the real position in the file. This
			// is important when reading exception handlers since those must be 4-byte aligned.
			// If we create a partial stream starting from rva, then position will be 0 and always
			// 4-byte aligned. All fat method bodies must be 4-byte aligned (the 64-bit CLR doesn't
			// decode unaligned fat headers). We must parse the method exactly the way the CLR parses it.
			// The CLR requires RVA and file offset to be equal mod 4 (FileAlignment >= 512 and the body
			// is inside one section) so the file offset can be used to check the alignment. If they're not
			// equal (eg. FileAlignment is 1), the position is made equal to the RVA mod 4, see below.
			var offset = metadata.PEImage.ToFileOffset(rva);
			if (offset == 0)
				return new CilBody();

			var reader = PEImage.CreateImageReader(metadata.PEImage);
			// The section's raw data could extend past the end of the file
			if ((uint)offset >= reader.Length)
				return new CilBody();
			uint rvaAlign = (uint)rva & 3;
			if (((uint)offset & 3) != rvaAlign && (uint)offset >= rvaAlign) {
				reader = reader.Slice((uint)offset - rvaAlign);
				reader.Position = rvaAlign;
			}
			else
				reader.Position = (uint)offset;
			var body = CreateBody(reader);
			// If the method can't be read, its end could be in the zeros after the section's data
			if (body.Instructions.Count == 0 && ReadSectionDataAndZeros(rva, (uint)offset, rvaAlign) is byte[] data) {
				reader = ByteArrayDataReaderFactory.CreateReader(data);
				reader.Position = rvaAlign;
				body = CreateBody(reader);
			}
			body.MetadataBodyModule = this;
			body.MetadataBodyRva = rva;
			return body;

			CilBody CreateBody(DataReader codeReader) {
				var bodyReader = new MethodBodyReader(this, codeReader, null, parameters, gpContext, Context, methodBodyReaderOptions) { IsOriginalBody = isOriginalBody };
				return bodyReader.Read() ? bodyReader.CreateCilBody() : new CilBody();
			}
		}

		// Returns padding bytes, the image from offset (a method) to the end of the section's data in the file and the zeros
		// that follow it when the image is mapped, or null if the method doesn't end in the zeros. The CLR only checks that
		// the method is in the section's memory if it maps the image: Windows loads a file, or .NET on Linux loads an image
		// with a writable section or with ReadyToRun code.
		byte[]? ReadSectionDataAndZeros(RVA rva, uint offset, uint padding) {
			var peImage = metadata.PEImage;
			if (peImage is not PEImage pe || !pe.HasZerosAfterSectionData || pe.ToImageSectionHeader(rva) is not ImageSectionHeader section)
				return null;
			if (section.VirtualSize <= section.SizeOfRawData)
				return null;
			ulong dataEnd = (ulong)section.PointerToRawData + section.SizeOfRawData;
			if (dataEnd > peImage.DataReaderFactory.Length || offset >= dataEnd)
				return null;
			uint dataLength = (uint)dataEnd - offset;
			// Only a method near the end of the data can end in the zeros, and real methods don't end with many zeros.
			// The data is copied, so don't let a file with many invalid methods use lots of time and memory.
			const uint maxDataLength = 0x100000, maxZeros = 0x1000;
			if (dataLength > maxDataLength)
				return null;
			uint zeros = Math.Min(section.VirtualSize - section.SizeOfRawData, maxZeros);
			var reader = peImage.CreateReader((FileOffset)offset, dataLength);
			// Most invalid methods (eg. all methods of an obfuscated file can be encrypted) don't end in the zeros
			if (!MethodEndsAfterData(reader, padding, zeros))
				return null;
			var data = new byte[padding + dataLength + zeros];
			reader.ReadBytes(data, (int)padding, (int)dataLength);
			return data;
		}

		// true if the method at the start of the reader ends after the end of the reader's data, but not more than zeros
		// bytes after it. rvaAlign is the method's RVA mod 4. See MethodBodyReader for the format.
		bool MethodEndsAfterData(DataReader reader, uint rvaAlign, uint zeros) {
			byte b = reader.ReadByte();
			ulong end;
			switch (b & 7) {
			case 2:
			case 6:
				end = 1 + ((uint)b >> 2);
				return end > reader.Length && end <= (ulong)reader.Length + zeros;
			case 3:
				if (reader.Length < 12)
					return true;
				uint headerSize = IsReadLikeMono ? 12 : ((uint)reader.ReadByte() >> 4) * 4;
				reader.Position = 4;
				end = (ulong)headerSize + reader.ReadUInt32();
				if (end > reader.Length)
					return end <= (ulong)reader.Length + zeros;
				// Exception handlers. They're only read if the code isn't inside the header.
				if ((b & 8) == 0 || headerSize < 12)
					return false;
				for (; ; ) {
					end = ((rvaAlign + end + 3) & ~3UL) - rvaAlign;
					if (end + 4 > reader.Length)
						return true;
					reader.Position = (uint)end;
					uint section = reader.ReadUInt32();
					bool isFat = (section & 0x40) != 0;
					uint size = isFat ? section >> 8 : section >> 8 & 0xFF;
					if (IsReadLikeMono ? (section & 1) != 0 : (section & 0x3F) == 1) {
						// 4 bytes and the handlers. The size should include the 4 bytes, but only the number of handlers is used.
						ulong handlersEnd = end + 4 + (isFat ? (IsReadLikeMono ? size / 24 : size / 24 & 0xFFFF) * 24 : size / 12 * 12);
						if (handlersEnd > reader.Length)
							return handlersEnd <= (ulong)reader.Length + zeros;
					}
					// Only Mono reads the next section
					if (!IsReadLikeMono || (section & 0x80) == 0 || size < 4)
						return false;
					end += isFat ? size : size - 2;
				}
			default:
				return false;
			}
		}

		/// <inheritdoc/>
		public MethodSig? ReadCalliSig(uint token, GenericParamContext gpContext) {
			// The CLR reads the signature of any row that has one, except MemberRef.
			// See coreclr: md/runtime/mdinternalro.cpp / GetSigFromToken()
			uint rid = MDToken.ToRID(token);
			return MDToken.ToTable(token) switch {
				Table.StandAloneSig => TablesStream.TryReadStandAloneSigRow(rid, out var standAloneSigRow) ? SignatureReader.ReadCalliSig(this, standAloneSigRow.Signature, gpContext) : null,
				Table.TypeSpec => TablesStream.TryReadTypeSpecRow(rid, out var typeSpecRow) ? SignatureReader.ReadCalliSig(this, typeSpecRow.Signature, gpContext) : null,
				Table.Method => TablesStream.TryReadMethodRow(rid, out var methodRow) ? SignatureReader.ReadCalliSig(this, methodRow.Signature, gpContext) : null,
				Table.Field => TablesStream.TryReadFieldRow(rid, out var fieldRow) ? SignatureReader.ReadCalliSig(this, fieldRow.Signature, gpContext) : null,
				_ => null,
			};
		}

		// Reads the signature of a method's locals if the token isn't the token of a StandAloneSig row with a LocalSig
		internal LocalSig? ReadLocalSig(uint token, GenericParamContext gpContext) {
			uint rid = MDToken.ToRID(token);
			// Mono ignores the token's table and the first byte of the signature
			if (IsReadLikeMono)
				return TablesStream.TryReadStandAloneSigRow(rid, out var standAloneSigRow) ? SignatureReader.ReadMonoLocalSig(this, standAloneSigRow.Signature, gpContext) : null;
			// The CLR doesn't check the token's table if the method is inlined: it reads the signature of any row that has
			// one, except MemberRef. It rejects the method if it's called without inlining it.
			return MDToken.ToTable(token) switch {
				Table.TypeSpec => TablesStream.TryReadTypeSpecRow(rid, out var typeSpecRow) ? ReadSignature(typeSpecRow.Signature, gpContext) as LocalSig : null,
				Table.Field => TablesStream.TryReadFieldRow(rid, out var fieldRow) ? ReadSignature(fieldRow.Signature, gpContext) as LocalSig : null,
				_ => null,
			};
		}

		// Rows in tables whose MD instances aren't cached when they contain generic parameters (TypeSpec,
		// MemberRef, MethodSpec, StandAloneSig) can be represented by more than one instance. Their custom
		// attributes and custom debug infos belong to the metadata row, so all instances share them.
		// Indexed by table, then by rid - 1. The arrays are only allocated when needed.
		readonly CustomAttributeCollection[][] sharedCustomAttributes = new CustomAttributeCollection[(int)Table.GenericParamConstraint + 1][];
		readonly List<PdbCustomDebugInfo>[][] sharedCustomDebugInfos = new List<PdbCustomDebugInfo>[(int)Table.GenericParamConstraint + 1][];

		static T[] GetOrCreateSharedArray<T>(T[][] arrays, Table table, uint rows) where T : class {
			var array = arrays[(int)table];
			if (array is null) {
				Interlocked.CompareExchange(ref arrays[(int)table], new T[rows], null);
				array = arrays[(int)table];
			}
			return array;
		}

		// Most members have no custom attributes, generic parameters, etc, so the methods below create
		// the smallest possible list if it's empty: no context and no delegate.
		// The delegates only need this module, so there's one per module instead of one per list. It
		// doesn't matter if two threads create the same delegate.
		Func<object?, int, CustomAttribute>? readCustomAttributeListElem;
		Func<RidList, int, FieldDef>? resolveFieldListElem;
		Func<RidList, int, MethodDef>? resolveMethodListElem;
		Func<RidList, int, ParamDef>? resolveParamListElem;
		Func<RidList, int, GenericParam>? resolveGenericParamListElem;
		Func<RidList, int, DeclSecurity>? resolveDeclSecurityListElem;
		Func<RidList, int, EventDef>? resolveEventListElem;
		Func<RidList, int, PropertyDef>? resolvePropertyListElem;
		Func<RidList, int, TypeDef>? resolveTypeDefListElem;

		internal CustomAttributeCollection CreateCustomAttributeCollection(Table table, uint rid) =>
			TryCreateCustomAttributeCollection(table, rid) ?? [];

		/// <summary>
		/// Same as <see cref="CreateCustomAttributeCollection"/> but returns <c>null</c> if the collection
		/// would be empty
		/// </summary>
		internal CustomAttributeCollection? TryCreateCustomAttributeCollection(Table table, uint rid) {
			var list = Metadata.GetCustomAttributeRidList(table, rid);
			if (list.Count == 0)
				return null;
			return new CustomAttributeCollection(list.Count, list, readCustomAttributeListElem ??= (list2, index) => ReadCustomAttribute(((RidList)list2!)[index])!);
		}

		internal LazyList<FieldDef> CreateFieldList(RidList list, IListListener<FieldDef>? listener) {
			if (list.Count == 0)
				return new(listener);
			return new LazyList<FieldDef, RidList>(list.Count, listener, list, resolveFieldListElem ??= (list2, index) => ResolveField(list2[index])!);
		}

		internal LazyList<MethodDef> CreateMethodList(RidList list, IListListener<MethodDef>? listener) {
			if (list.Count == 0)
				return new(listener);
			return new LazyList<MethodDef, RidList>(list.Count, listener, list, resolveMethodListElem ??= (list2, index) => ResolveMethod(list2[index])!);
		}

		internal LazyList<ParamDef> CreateParamList(RidList list, IListListener<ParamDef>? listener) {
			if (list.Count == 0)
				return new(listener);
			return new LazyList<ParamDef, RidList>(list.Count, listener, list, resolveParamListElem ??= (list2, index) => ResolveParam(list2[index])!);
		}

		internal LazyList<GenericParam> CreateGenericParamList(RidList list, IListListener<GenericParam>? listener) {
			if (list.Count == 0)
				return new(listener);
			return new LazyList<GenericParam, RidList>(list.Count, listener, list, resolveGenericParamListElem ??= (list2, index) => ResolveGenericParam(list2[index])!);
		}

		internal LazyList<DeclSecurity> CreateDeclSecurityList(RidList list, IListListener<DeclSecurity>? listener) {
			if (list.Count == 0)
				return new(listener);
			return new LazyList<DeclSecurity, RidList>(list.Count, listener, list, resolveDeclSecurityListElem ??= (list2, index) => ResolveDeclSecurity(list2[index])!);
		}

		internal LazyList<EventDef> CreateEventList(RidList list, IListListener<EventDef>? listener) {
			if (list.Count == 0)
				return new(listener);
			return new LazyList<EventDef, RidList>(list.Count, listener, list, resolveEventListElem ??= (list2, index) => ResolveEvent(list2[index])!);
		}

		internal LazyList<PropertyDef> CreatePropertyList(RidList list, IListListener<PropertyDef>? listener) {
			if (list.Count == 0)
				return new(listener);
			return new LazyList<PropertyDef, RidList>(list.Count, listener, list, resolvePropertyListElem ??= (list2, index) => ResolveProperty(list2[index])!);
		}

		internal LazyList<TypeDef> CreateTypeDefList(RidList list, IListListener<TypeDef>? listener) {
			if (list.Count == 0)
				return new(listener);
			return new LazyList<TypeDef, RidList>(list.Count, listener, list, resolveTypeDefListElem ??= (list2, index) => ResolveTypeDef(list2[index])!);
		}

		/// <summary>
		/// Gets the custom attributes of a row. All instances of the same row share the same collection.
		/// </summary>
		/// <param name="table">Table</param>
		/// <param name="rid">The original row ID</param>
		/// <returns>The custom attribute collection</returns>
		internal CustomAttributeCollection GetSharedCustomAttributes(Table table, uint rid) {
			var mdTable = TablesStream.Get(table);
			if (mdTable is null || !mdTable.IsValidRID(rid))
				return CreateCustomAttributeCollection(table, rid);
			var array = GetOrCreateSharedArray(sharedCustomAttributes, table, mdTable.Rows);
			ref var elem = ref array[unchecked(rid - 1)];
			if (elem is null)
				Interlocked.CompareExchange(ref elem, CreateCustomAttributeCollection(table, rid), null);
			return elem;
		}

		/// <summary>
		/// Gets the custom debug infos of a row. All instances of the same row share the same list.
		/// </summary>
		/// <param name="table">Table, but not <see cref="Table.Method"/></param>
		/// <param name="rid">The original row ID</param>
		/// <returns>The custom debug info list</returns>
		internal List<PdbCustomDebugInfo> GetSharedCustomDebugInfos(Table table, uint rid) {
			// Don't cache anything if there's no PDB file yet since it could be loaded later
			var mdTable = TablesStream.Get(table);
			if (pdbState is null || mdTable is null || !mdTable.IsValidRID(rid))
				return CreateCustomDebugInfos(table, rid);
			var array = GetOrCreateSharedArray(sharedCustomDebugInfos, table, mdTable.Rows);
			ref var elem = ref array[unchecked(rid - 1)];
			if (elem is null)
				Interlocked.CompareExchange(ref elem, CreateCustomDebugInfos(table, rid), null);
			return elem;
		}

		List<PdbCustomDebugInfo> CreateCustomDebugInfos(Table table, uint rid) {
			var list = new List<PdbCustomDebugInfo>();
			// The generic param context is only used by method CDIs. These are row CDIs so they're shared
			// by all generic contexts.
			InitializeCustomDebugInfos(new MDToken(table, rid), new GenericParamContext(), list);
			return list;
		}

		/// <summary>
		/// Returns the owner type of a field
		/// </summary>
		/// <param name="field">The field</param>
		/// <returns>The owner type or <c>null</c> if none</returns>
		internal TypeDef? GetOwnerType(FieldDefMD field) => ResolveTypeDef(Metadata.GetOwnerTypeOfField(field.OrigRid));

		/// <summary>
		/// Returns the owner type of a method
		/// </summary>
		/// <param name="method">The method</param>
		/// <returns>The owner type or <c>null</c> if none</returns>
		internal TypeDef? GetOwnerType(MethodDefMD method) => ResolveTypeDef(Metadata.GetOwnerTypeOfMethod(method.OrigRid));

		/// <summary>
		/// Returns the owner type of an event
		/// </summary>
		/// <param name="evt">The event</param>
		/// <returns>The owner type or <c>null</c> if none</returns>
		internal TypeDef? GetOwnerType(EventDefMD evt) => ResolveTypeDef(Metadata.GetOwnerTypeOfEvent(evt.OrigRid));

		/// <summary>
		/// Returns the owner type of a property
		/// </summary>
		/// <param name="property">The property</param>
		/// <returns>The owner type or <c>null</c> if none</returns>
		internal TypeDef? GetOwnerType(PropertyDefMD property) => ResolveTypeDef(Metadata.GetOwnerTypeOfProperty(property.OrigRid));

		/// <summary>
		/// Returns the owner type/method of a generic param
		/// </summary>
		/// <param name="gp">The generic param</param>
		/// <returns>The owner type/method or <c>null</c> if none</returns>
		internal ITypeOrMethodDef? GetOwner(GenericParamMD gp) => ResolveTypeOrMethodDef(Metadata.GetOwnerOfGenericParam(gp.OrigRid));

		/// <summary>
		/// Gets the index of a generic param in the rows of its owner
		/// </summary>
		/// <param name="gp">The generic param</param>
		/// <param name="index">Updated with the index</param>
		/// <returns><c>false</c> if it has no owner or if its index is 0xFFFF or more</returns>
		internal bool TryGetGenericParamIndex(GenericParamMD gp, out ushort index) => metadata.TryGetGenericParamIndex(gp.OrigRid, out index);

		/// <summary>
		/// Returns the owner generic param of a generic param constraint
		/// </summary>
		/// <param name="gpc">The generic param constraint</param>
		/// <returns>The owner generic param or <c>null</c> if none</returns>
		internal GenericParam? GetOwner(GenericParamConstraintMD gpc) => ResolveGenericParam(Metadata.GetOwnerOfGenericParamConstraint(gpc.OrigRid));

		/// <summary>
		/// Returns the owner method of a param
		/// </summary>
		/// <param name="pd">The param</param>
		/// <returns>The owner method or <c>null</c> if none</returns>
		internal MethodDef? GetOwner(ParamDefMD pd) => ResolveMethod(Metadata.GetOwnerOfParam(pd.OrigRid));

		/// <summary>
		/// Reads a module. It's read with the same options as this module, except the PDB options.
		/// </summary>
		/// <param name="fileRid">File rid</param>
		/// <param name="owner">The assembly owning the module we should read</param>
		/// <returns>A new <see cref="ModuleDefMD"/> instance or <c>null</c> if <paramref name="fileRid"/>
		/// is invalid or if it's not a .NET module.</returns>
		internal ModuleDefMD? ReadModule(uint fileRid, AssemblyDef? owner) {
			var fileName = GetModuleFilename(GetBaseDirectoryOfImage(), fileRid);
			// A file that dnlib found (not one the user gave): a FIFO or a link to a pipe (eg. /dev/stdin) would block
			if (fileName is null || !RegularFile.HasData(fileName))
				return null;
			ModuleDefMD? module;
			try {
				module = Load(fileName, otherModuleOptions);
			}
			catch {
				module = null;
			}
			if (module is not null) {
				// share context
				module.context = context;

				var asm = module.Assembly;
				if (asm is not null && asm != owner)
					asm.Modules.Remove(module);
			}
			return module;
		}

		/// <summary>
		/// Gets a list of all <c>File</c> rids that are .NET modules. Call <see cref="ReadModule(uint,AssemblyDef)"/>
		/// to read one of these modules.
		/// </summary>
		/// <returns>A new <see cref="RidList"/> instance</returns>
		internal RidList GetModuleRidList() {
			if (moduleRidList is null)
				InitializeModuleList();
			return moduleRidList.Value;
		}

		[MemberNotNull(nameof(moduleRidList))]
		void InitializeModuleList() {
			if (moduleRidList is not null)
				return;
			uint rows = TablesStream.FileTable.Rows;
			var newModuleRidList = new List<uint>((int)rows);

			var baseDir = GetBaseDirectoryOfImage();
			for (uint fileRid = 1; fileRid <= rows; fileRid++) {
				if (GetModuleFilename(baseDir, fileRid) is not null)
					newModuleRidList.Add(fileRid);
			}
			Interlocked.CompareExchange(ref moduleRidList, new StrongBox<RidList>(RidList.Create(newModuleRidList)), null);
		}

		// Returns null if it's not a .NET module. FileDef isn't used: the module's file still has its original name if the
		// FileDef was renamed.
		string? GetModuleFilename(string? baseDir, uint fileRid) {
			// AssemblyDef.Modules reads the other modules when they're needed, eg. in a loop that disposes all modules, and
			// this is the first one. A module that wasn't read before that isn't needed.
			if (IsDisposed)
				return null;
			if (!TablesStream.TryReadFileRow(fileRid, out var row) || ((FileAttributes)row.Flags & FileAttributes.ContainsNoMetadata) != 0)
				return null;
			return GetValidFilename(baseDir, UTF8String.ToSystemString(StringsStream.ReadNoNull(row.Name)));
		}

		/// <summary>
		/// Concatenates the inputs and returns the result if it's a valid path
		/// </summary>
		/// <param name="baseDir">Base dir</param>
		/// <param name="name">File name</param>
		/// <returns>Full path to the file or <c>null</c> if one of the inputs is invalid</returns>
		static string? GetValidFilename(string? baseDir, string name) {
			if (baseDir is null)
				return null;

			string pathName;
			try {
				if (name.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
					return null;
				// The CLR only loads a file that's in the directory of the assembly: a name with a directory (it
				// could also be a full path or a path to another computer) isn't loaded
				if (name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0)
					return null;
				pathName = Path.Combine(baseDir, name);
				var fullPath = Path.GetFullPath(pathName);
				if (pathName != fullPath) {
					// Windows ignores dots and spaces at the end of a file name, and the CLR loads that file
					if (!IsWindows() || pathName.TrimEnd(dotsAndSpaces) != fullPath)
						return null;
				}
				if (!File2.Exists(pathName))
					return null;
			}
			catch {
				return null;
			}

			return pathName;
		}

		static readonly char[] dotsAndSpaces = ['.', ' '];

		static bool IsWindows() =>
#if NETSTANDARD || NETCOREAPP
			RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
#else
			Path.DirectorySeparatorChar == '\\';
#endif

		/// <summary>
		/// Gets the base directory where this .NET module is located on disk
		/// </summary>
		/// <returns>Base directory (a full path, <see cref="GetValidFilename"/> needs one) or <c>null</c> if unknown or
		/// if an error occurred</returns>
		string? GetBaseDirectoryOfImage() {
			var imageFileName = Location;
			if (String2.IsNullOrEmpty(imageFileName))
				return null;
			try {
				// Location can be a relative path or have "." or ".." (eg. it has a setter)
				return Path.GetDirectoryName(Path.GetFullPath(imageFileName));
			}
			catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or System.Security.SecurityException) {
			}
			return null;
		}

		/// <summary>
		/// Creates a <see cref="Resource"/> instance
		/// </summary>
		/// <param name="rid"><c>ManifestResource</c> rid</param>
		/// <returns>A new <see cref="Resource"/> instance</returns>
		Resource CreateResource(uint rid) {
			if (!TablesStream.TryReadManifestResourceRow(rid, out var row))
				return new EmbeddedResource(UTF8String.Empty, Array2.Empty<byte>(), 0) { Rid = rid };

			var mr = ResolveManifestResource(rid);
			if (mr is null)
				return new EmbeddedResource(UTF8String.Empty, Array2.Empty<byte>(), 0) { Rid = rid };

			// The CLR decodes an Implementation with an invalid tag as a nil File token, ie. it's an embedded resource
			if (!CodedToken.Implementation.Decode(row.Implementation, out MDToken token))
				token = new MDToken(Table.File, 0);

			if (token.Rid == 0) {
				if (TryCreateResourceStream(mr.Offset, out var dataReaderFactory, out uint resourceOffset, out uint resourceLength))
					return new EmbeddedResourceMD(this, mr, dataReaderFactory, resourceOffset, resourceLength);
				return new EmbeddedResourceMD(this, mr, Array2.Empty<byte>());
			}

			if (mr.Implementation is FileDef file)
				return new LinkedResourceMD(this, mr, file);

			if (mr.Implementation is AssemblyRef asmRef)
				return new AssemblyLinkedResourceMD(this, mr, asmRef);

			return new EmbeddedResourceMD(this, mr, Array2.Empty<byte>());
		}

		bool TryCreateResourceStream(uint offset, [NotNullWhen(true)] out DataReaderFactory? dataReaderFactory, out uint resourceOffset, out uint resourceLength) {
			dataReaderFactory = null;
			resourceOffset = 0;
			resourceLength = 0;

			try {
				var peImage = metadata.PEImage;
				var cor20Header = metadata.ImageCor20Header;
				var resources = cor20Header.Resources;
				if (resources.VirtualAddress == 0 || resources.Size == 0)
					return false;
				// Every resource is checked to be in the resources directory. If the image is in memory, the directory
				// must be in a section, like the CLR checks it (PEDecoder::CheckCorHeader()): there can be pages without
				// memory outside the sections (eg. between the headers and the first section), and .NET can't catch
				// an access violation.
				if (peImage.MayHaveInvalidAddresses && !IsInOneSection(peImage, resources.VirtualAddress, resources.Size))
					return false;
				var fullReader = PEImage.CreateImageReader(peImage);

				var resourcesBaseOffs = (uint)peImage.ToFileOffset(resources.VirtualAddress);
				if (resourcesBaseOffs == 0 || (ulong)resourcesBaseOffs + offset > uint.MaxValue)
					return false;
				if ((ulong)offset + 4 > resources.Size)
					return false;
				if ((ulong)resourcesBaseOffs + offset + 4 > fullReader.Length)
					return false;
				fullReader.Position = resourcesBaseOffs + offset;
				resourceLength = fullReader.ReadUInt32();   // Could throw
				resourceOffset = fullReader.Position;
				if (resourceLength == 0)
					return false;
				if ((ulong)fullReader.Position - resourcesBaseOffs + resourceLength - 1 >= resources.Size)
					return false;
				// The end of the resource can be in the zeros after the section's data (Windows maps the file)
				if (peImage is PEImage pe && pe.HasZerosAfterSectionData && pe.ToImageSectionHeader(resources.VirtualAddress) is ImageSectionHeader section &&
					resourceOffset + (ulong)resourceLength > (ulong)section.PointerToRawData + section.SizeOfRawData && resourceLength <= int.MaxValue &&
					(ulong)(uint)resources.VirtualAddress + offset + 4 <= uint.MaxValue &&
					ReadDataAtOnce(resources.VirtualAddress + offset + 4, (int)resourceLength) is byte[] data) {
					dataReaderFactory = ByteArrayDataReaderFactory.Create(data, peImage.Filename);
					resourceOffset = 0;
					return true;
				}
				if ((ulong)fullReader.Position + resourceLength > fullReader.Length)
					return false;

				dataReaderFactory = peImage.DataReaderFactory;
				return true;
			}
			catch (IOException) {
			}
			return false;
		}

		// true if [rva, rva + size) is in the memory of one section (its VirtualSize, or SizeOfRawData if it's 0,
		// like the Windows loader)
		static bool IsInOneSection(IPEImage peImage, RVA rva, uint size) {
			foreach (var section in peImage.ImageSectionHeaders) {
				ulong start = (uint)section.VirtualAddress;
				ulong end = start + section.LoadedVirtualSize;
				if ((uint)rva >= start && (uint)rva < end)
					return (ulong)(uint)rva + size <= end;
			}
			return false;
		}

		/// <summary>
		/// Reads a <see cref="CustomAttribute"/>
		/// </summary>
		/// <param name="caRid">Custom attribute rid</param>
		/// <returns>A new <see cref="CustomAttribute"/> instance or <c>null</c> if
		/// <paramref name="caRid"/> is invalid</returns>
		public CustomAttribute? ReadCustomAttribute(uint caRid) => ReadCustomAttribute(caRid, new GenericParamContext());

		/// <summary>
		/// Reads a <see cref="CustomAttribute"/>
		/// </summary>
		/// <param name="caRid">Custom attribute rid</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="CustomAttribute"/> instance or <c>null</c> if
		/// <paramref name="caRid"/> is invalid</returns>
		public CustomAttribute? ReadCustomAttribute(uint caRid, GenericParamContext gpContext) {
			if (!TablesStream.TryReadCustomAttributeRow(caRid, out var caRow))
				return null;
			if (gpContext.IsEmpty && GetGenericAttributeConstructor(caRow.Type) is GenericAttributeConstructor genericCtor)
				return CustomAttributeReader.Read(this, genericCtor, caRow.Value);
			return CustomAttributeReader.Read(this, ResolveCustomAttributeType(caRow.Type, gpContext), caRow.Value, gpContext);
		}

		// A MemberRef with generic parameters isn't cached, see SimpleLazyList2: every generic attribute (eg. [My<int>(1)])
		// would have its own copy of its constructor. All attributes are read without a generic parameter context, so they can
		// share it, like other attributes share their constructor.
		GenericAttributeConstructor? GetGenericAttributeConstructor(uint codedToken) {
			if (!CodedToken.CustomAttributeType.Decode(codedToken, out uint token) || MDToken.ToTable(token) != Table.MemberRef)
				return null;
			uint rid = MDToken.ToRID(token);
			var ctors = genericAttributeConstructors;
			if (ctors is not null && rid != 0 && rid - 1 < (uint)ctors.Length && ctors[rid - 1] is GenericAttributeConstructor cachedCtor)
				return cachedCtor;
			if (ResolveMemberRef(rid) is not MemberRefMD memberRef || !((IContainsGenericParameter2)memberRef).ContainsGenericParameter)
				return null;
			if (ctors is null) {
				Interlocked.CompareExchange(ref genericAttributeConstructors, new GenericAttributeConstructor?[TablesStream.MemberRefTable.Rows], null);
				ctors = genericAttributeConstructors;
			}
			Interlocked.CompareExchange(ref ctors[rid - 1], new GenericAttributeConstructor(memberRef), null);
			return ctors[rid - 1];
		}
		GenericAttributeConstructor?[]? genericAttributeConstructors;

		/// <summary>
		/// Reads data somewhere in the address space of the image
		/// </summary>
		/// <param name="rva">RVA of data</param>
		/// <param name="size">Size of data</param>
		/// <returns>All the data or <c>null</c> if <paramref name="rva"/> or <paramref name="size"/>
		/// is invalid</returns>
		public byte[]? ReadDataAt(RVA rva, int size) => ReadDataAt(rva, size, isReadOnce: false);

		// Reads data that is cached by the caller (the initial value of a field, a resource). All of it can be in memory at
		// the same time: many rows of a tiny file can reference the same 16 MB of zeros, so the total size is limited.
		internal byte[]? ReadDataAtOnce(RVA rva, int size) => ReadDataAt(rva, size, isReadOnce: true);

		// Reads the data of a field whose size isn't known: everything up to the next thing with a known address or the end
		// of the section's data
		internal byte[]? ReadDataUpToNextItem(RVA rva) {
			if ((Metadata.PEImage as PEImage)?.ToImageSectionHeader(rva) is not { } section)
				return null;
			ulong start = (uint)rva;
			ulong end = (ulong)(uint)section.VirtualAddress + Math.Min(section.SizeOfRawData, section.LoadedVirtualSize);
			// The rest of the section is zeros. A Webcil file has no zeros, but the runtimes can use data after the virtual size.
			if (start >= end)
				end = (ulong)(uint)section.VirtualAddress + (Metadata.PEImage is PEImage { IsWebcil: true } ? section.SizeOfRawData : section.LoadedVirtualSize);
			var rvas = itemRvas ??= GetItemRvas();
			int index = Array.BinarySearch(rvas, (uint)rva);
			// Several things can have the same address
			for (index = index < 0 ? ~index : index; index < rvas.Length; index++) {
				if (rvas[index] > start) {
					end = Math.Min(end, rvas[index]);
					break;
				}
			}
			return start < end && end - start < int.MaxValue ? ReadDataAtOnce(rva, (int)(end - start)) : null;
		}
		volatile uint[]? itemRvas;

		// Gets the sorted addresses of the data of the fields, the method bodies and the data directories
		uint[] GetItemRvas() {
			var rvas = new List<uint>();
			for (uint rid = 1; rid <= TablesStream.FieldRVATable.Rows; rid++) {
				if (TablesStream.TryReadFieldRVARow(rid, out var fieldRow))
					rvas.Add(fieldRow.RVA);
			}
			for (uint rid = 1; rid <= TablesStream.MethodTable.Rows; rid++) {
				if (TablesStream.TryReadMethodRow(rid, out var methodRow))
					rvas.Add(methodRow.RVA);
			}
			var directories = Metadata.PEImage.ImageNTHeaders.OptionalHeader.DataDirectories;
			for (int i = 0; i < directories.Length; i++) {
				// The address of the certificates is a file offset
				const int securityDirectory = 4;
				if (i != securityDirectory && directories[i].Size != 0)
					rvas.Add((uint)directories[i].VirtualAddress);
			}
			var header = Metadata.ImageCor20Header;
			foreach (var directory in new[] { header.Metadata, header.Resources, header.StrongNameSignature, header.CodeManagerTable, header.VTableFixups, header.ExportAddressTableJumps, header.ManagedNativeHeader }) {
				if (directory.Size != 0)
					rvas.Add((uint)directory.VirtualAddress);
			}
			var result = rvas.ToArray();
			Array.Sort(result);
			return result;
		}

		// Returns false if too much data that isn't in the file has been read. Call it when nothing else can fail: the size
		// is added to the total size.
		bool CanAllocateZeroFilledData(ulong size, bool isReadOnce) {
			uint fileLength = Metadata.PEImage.DataReaderFactory.Length;
			if (size <= fileLength)
				return true;
			if (size > maxZeroFilledData)
				return false;
			if (!isReadOnce)
				return true;
			if (Interlocked.Add(ref totalZeroFilledData, (long)size) <= maxTotalZeroFilledData)
				return true;
			Interlocked.Add(ref totalZeroFilledData, -(long)size);
			return false;
		}
		long totalZeroFilledData;

		byte[]? ReadDataAt(RVA rva, int size, bool isReadOnce) {
			if (size < 0)
				return null;
			var peImage = Metadata.PEImage;
			// It isn't mapped: the next bytes of the file, and not zeros, are after the data of a section
			if (peImage is PEImage { IsWebcil: true }) {
				var webcilReader = peImage.CreateReader(rva, (uint)size);
				return webcilReader.Length == (uint)size ? webcilReader.ReadBytes(size) : null;
			}
			// Data past a section's raw data but inside its virtual size (eg. .bss) isn't in the file and is
			// zero-initialized when the image is mapped. ToFileOffset() returns 0 for such RVAs.
			if (peImage is PEImage pe && pe.IsFileImageLayout && pe.ToImageSectionHeader(rva) is ImageSectionHeader section) {
				uint offset = rva - section.VirtualAddress;
				uint virtualSize = PEInfo.AlignUpWrap(section.LoadedVirtualSize, peImage.ImageNTHeaders.OptionalHeader.SectionAlignment);
				uint rawSize = section.SizeOfRawData;
				ulong end = (ulong)offset + (uint)size;
				if (end > rawSize && end <= virtualSize) {
					// The zero-filled part isn't in the file so its size isn't bounded by the file size. Don't allow
					// huge allocations from tiny files. C++/CLI code can have big arrays that are all zeros.
					ulong zeroLength = end - Math.Max(offset, rawSize);
					uint rawLength = offset < rawSize ? rawSize - offset : 0;
					ulong rawOffset = (ulong)section.PointerToRawData + offset;
					if (rawLength != 0 && rawOffset + rawLength > peImage.DataReaderFactory.Length)
						return null;
					if (!CanAllocateZeroFilledData(zeroLength, isReadOnce))
						return null;
					var data = new byte[size];
					if (rawLength != 0) {
						var rawReader = peImage.CreateReader((FileOffset)rawOffset, rawLength);
						rawReader.ReadBytes(data, 0, (int)rawLength);
					}
					return data;
				}
				// If all of it is in the file, it's read below (Mono ignores the virtual size)
				if (end > Math.Max(rawSize, virtualSize))
					return ReadDataOfSections(pe, rva, (uint)size, isReadOnce);
			}
			// ToFileOffset() returns 0 if the RVA is invalid (eg. it's past SizeOfImage)
			var fileOffset = peImage.ToFileOffset(rva);
			if (rva != 0 && fileOffset == 0) {
				// The CLR uses the RVA as the file offset if it's not in a section, also if it's past SizeOfImage
				if (peImage is not PEImage pe2 || !pe2.IsFileImageLayout || pe2.ToImageSectionHeader(rva) is not null || (uint)rva >= peImage.DataReaderFactory.Length)
					return null;
				fileOffset = (FileOffset)rva;
			}
			var reader = peImage.CreateReader(fileOffset, (uint)size);
			if (reader.Length < (uint)size)
				return null;
			return reader.ReadBytes(size);
		}

		const uint maxZeroFilledData = 16 * 1024 * 1024;
		const long maxTotalZeroFilledData = 256 * 1024 * 1024;

		// Reads data that starts in one section and ends in another one: it's what's in memory if the image is mapped (that's
		// what Windows does with a file)
		byte[]? ReadDataOfSections(PEImage peImage, RVA rva, uint size, bool isReadOnce) {
			ulong start = (uint)rva, end = start + size;
			if (end > peImage.ImageNTHeaders.OptionalHeader.SizeOfImage)
				return null;
			// Sections can't overlap. A file can have 65535 sections, don't copy the same data that many times.
			if (peImage.GetSectionsWithRawData(start, end, size) is not { } sectionIndexes)
				return null;
			var parts = new List<KeyValuePair<int, DataReader>>();
			foreach (int sectionIndex in sectionIndexes) {
				var section = peImage.ImageSectionHeaders[sectionIndex];
				ulong sectionStart = (uint)section.VirtualAddress;
				ulong copyStart = Math.Max(start, sectionStart);
				ulong copyEnd = Math.Min(end, sectionStart + section.SizeOfRawData);
				ulong offset = section.PointerToRawData + (copyStart - sectionStart);
				uint length = (uint)(copyEnd - copyStart);
				if (offset + length > peImage.DataReaderFactory.Length)
					return null;
				parts.Add(new KeyValuePair<int, DataReader>((int)(copyStart - start), peImage.CreateReader((FileOffset)offset, length)));
			}
			// Don't allow huge allocations from tiny files, see ReadDataAt()
			if (!CanAllocateZeroFilledData(size, isReadOnce))
				return null;
			var data = new byte[size];
			foreach (var part in parts) {
				var reader = part.Value;
				reader.ReadBytes(data, part.Key, (int)reader.Length);
			}
			return data;
		}

		/// <summary>
		/// Gets the native entry point or 0 if none
		/// </summary>
		public RVA GetNativeEntryPoint() {
			var cor20Header = Metadata.ImageCor20Header;
			if ((cor20Header.Flags & ComImageFlags.NativeEntryPoint) == 0)
				return 0;
			return (RVA)cor20Header.EntryPointToken_or_RVA;
		}

		/// <summary>
		/// Gets the managed entry point (a Method or a File) or null if none
		/// </summary>
		public IManagedEntryPoint? GetManagedEntryPoint() {
			var cor20Header = Metadata.ImageCor20Header;
			if ((cor20Header.Flags & ComImageFlags.NativeEntryPoint) != 0)
				return null;
			return ResolveToken(cor20Header.EntryPointToken_or_RVA) as IManagedEntryPoint;
		}

		/// <summary>
		/// Reads a new <see cref="FieldDefMD"/> instance. This one is not cached.
		/// </summary>
		/// <param name="rid">Row ID</param>
		/// <returns>A new <see cref="FieldDefMD"/> instance</returns>
		internal FieldDefMD ReadField(uint rid) => new(this, rid);

		/// <summary>
		/// Reads a new <see cref="MethodDefMD"/> instance. This one is not cached.
		/// </summary>
		/// <param name="rid">Row ID</param>
		/// <returns>A new <see cref="MethodDefMD"/> instance</returns>
		internal MethodDefMD ReadMethod(uint rid) => new(this, rid);

		/// <summary>
		/// Reads a new <see cref="EventDefMD"/> instance. This one is not cached.
		/// </summary>
		/// <param name="rid">Row ID</param>
		/// <returns>A new <see cref="EventDefMD"/> instance</returns>
		internal EventDefMD ReadEvent(uint rid) => new(this, rid);

		/// <summary>
		/// Reads a new <see cref="PropertyDefMD"/> instance. This one is not cached.
		/// </summary>
		/// <param name="rid">Row ID</param>
		/// <returns>A new <see cref="PropertyDefMD"/> instance</returns>
		internal PropertyDefMD ReadProperty(uint rid) => new(this, rid);

		/// <summary>
		/// Reads a new <see cref="ParamDefMD"/> instance. This one is not cached.
		/// </summary>
		/// <param name="rid">Row ID</param>
		/// <returns>A new <see cref="ParamDefMD"/> instance</returns>
		internal ParamDefMD ReadParam(uint rid) => new(this, rid);

		/// <summary>
		/// Reads a new <see cref="GenericParamMD"/> instance. This one is not cached.
		/// </summary>
		/// <param name="rid">Row ID</param>
		/// <returns>A new <see cref="GenericParamMD"/> instance</returns>
		internal GenericParamMD ReadGenericParam(uint rid) => new(this, rid);

		/// <summary>
		/// Reads a new <see cref="GenericParamConstraintMD"/> instance. This one is not cached.
		/// </summary>
		/// <param name="rid">Row ID</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="GenericParamConstraintMD"/> instance</returns>
		internal GenericParamConstraintMD ReadGenericParamConstraint(uint rid, GenericParamContext gpContext) => new(this, rid, gpContext);

		/// <summary>
		/// Reads a method body
		/// </summary>
		/// <param name="method">Method</param>
		/// <param name="rva">Method RVA</param>
		/// <param name="implAttrs">Method impl attrs</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <param name="readCustomDebugInfos"><c>true</c> to also read the method's custom debug infos if it has a CIL body</param>
		/// <param name="customDebugInfos">The method's custom debug infos or <c>null</c> if they weren't read</param>
		/// <returns>A <see cref="MethodBody"/> or <c>null</c> if none</returns>
		internal MethodBody? ReadMethodBody(MethodDefMD method, RVA rva, MethodImplAttributes implAttrs, GenericParamContext gpContext, bool readCustomDebugInfos, out IList<PdbCustomDebugInfo>? customDebugInfos) {
			customDebugInfos = null;
			var mDec = MethodDecrypter;
			if (mDec is not null && mDec.GetMethodBody(method.OrigRid, rva, method.Parameters, gpContext, out var mb)) {
				if (mb is CilBody cilBody)
					customDebugInfos = pdbState?.InitializeMethodBody(this, method, cilBody, readCustomDebugInfos);
				return mb;
			}

			if (rva == 0)
				return null;
			var codeType = implAttrs & MethodImplAttributes.CodeTypeMask;
			if (codeType == MethodImplAttributes.IL) {
				var body = ReadCilBody(method.Parameters, rva, gpContext, isOriginalBody: true);
				customDebugInfos = pdbState?.InitializeMethodBody(this, method, body, readCustomDebugInfos);
				return body;
			}
			if (codeType == MethodImplAttributes.Native)
				return new NativeMethodBody(rva);
			return null;
		}

		internal void InitializeCustomDebugInfos(MethodDefMD method, CilBody? body, IList<PdbCustomDebugInfo> customDebugInfos) =>
			pdbState?.InitializeCustomDebugInfos(method, body, customDebugInfos);

		/// <summary>
		/// Reads a string from the #US heap
		/// </summary>
		/// <param name="token">String token</param>
		/// <returns>A non-null string</returns>
		public string ReadUserString(uint token) {
			var sDec = StringDecrypter;
			if (sDec is not null) {
				var s = sDec.ReadUserString(token);
				if (s is not null)
					return s;
			}
			return USStream.ReadNoNull(token & 0x00FFFFFF);
		}

		internal MethodExportInfo? GetExportInfo(uint methodRid) {
			if (methodExportInfoProvider is null)
				InitializeMethodExportInfoProvider();
			return methodExportInfoProvider.GetMethodExportInfo(0x06000000 + methodRid);
		}

		[MemberNotNull(nameof(methodExportInfoProvider))]
		void InitializeMethodExportInfoProvider() =>
			Interlocked.CompareExchange(ref methodExportInfoProvider, new MethodExportInfoProvider(this), null);
		MethodExportInfoProvider? methodExportInfoProvider;

		/// <summary>
		/// Writes the mixed-mode module to a file on disk. If the file exists, it will be overwritten.
		/// </summary>
		/// <remarks>Don't write to a file that a module was loaded from with a file name (eg.
		/// <see cref="ModuleDefMD.Load(string, ModuleCreationOptions)"/>) and that hasn't been disposed: the file is
		/// memory mapped and is still read while it's written. The writer throws an <see cref="System.IO.IOException"/>
		/// if it sees that it's such a file, but it can't detect every other name of the file (eg. a hard link),
		/// and then the process can crash. Load the module from a <c>byte[]</c> or write it to another file.</remarks>
		/// <param name="filename">Filename</param>
		/// <exception cref="NotSupportedException">The module was read from a Webcil file (<see cref="PEImage.IsWebcil"/>), use <c>Write()</c></exception>
		public void NativeWrite(string filename) => NativeWrite(filename, null);

		/// <summary>
		/// Writes the mixed-mode module to a file on disk. If the file exists, it will be overwritten.
		/// </summary>
		/// <remarks>Don't write to a file that a module was loaded from with a file name (eg.
		/// <see cref="ModuleDefMD.Load(string, ModuleCreationOptions)"/>) and that hasn't been disposed: the file is
		/// memory mapped and is still read while it's written. The writer throws an <see cref="System.IO.IOException"/>
		/// if it sees that it's such a file, but it can't detect every other name of the file (eg. a hard link),
		/// and then the process can crash. Load the module from a <c>byte[]</c> or write it to another file.</remarks>
		/// <param name="filename">Filename</param>
		/// <param name="options">Writer options</param>
		/// <exception cref="NotSupportedException">The module was read from a Webcil file (<see cref="PEImage.IsWebcil"/>), use <c>Write()</c></exception>
		public void NativeWrite(string filename, DNW.NativeModuleWriterOptions? options) {
			var writer = new DNW.NativeModuleWriter(this, options ?? new DNW.NativeModuleWriterOptions(this, optimizeImageSize: true));
			writer.Write(filename);
		}

		/// <summary>
		/// Writes the mixed-mode module to a stream.
		/// </summary>
		/// <param name="dest">Destination stream</param>
		/// <exception cref="NotSupportedException">The module was read from a Webcil file (<see cref="PEImage.IsWebcil"/>), use <c>Write()</c></exception>
		public void NativeWrite(Stream dest) => NativeWrite(dest, null);

		/// <summary>
		/// Writes the mixed-mode module to a stream.
		/// </summary>
		/// <param name="dest">Destination stream</param>
		/// <param name="options">Writer options</param>
		/// <exception cref="NotSupportedException">The module was read from a Webcil file (<see cref="PEImage.IsWebcil"/>), use <c>Write()</c></exception>
		public void NativeWrite(Stream dest, DNW.NativeModuleWriterOptions? options) {
			var writer = new DNW.NativeModuleWriter(this, options ?? new DNW.NativeModuleWriterOptions(this, optimizeImageSize: true));
			writer.Write(dest);
		}

		/// <summary>
		/// Reads data from the #Blob. The following columns are returned:
		/// Field.Signature
		/// Method.Signature
		/// MemberRef.Signature
		/// Constant.Value
		/// CustomAttribute.Value
		/// FieldMarshal.NativeType
		/// DeclSecurity.PermissionSet
		/// StandAloneSig.Signature
		/// Property.Type
		/// TypeSpec.Signature
		/// Assembly.PublicKey
		/// AssemblyRef.PublicKeyOrToken
		/// File.HashValue
		/// MethodSpec.Instantiation
		/// </summary>
		/// <param name="token">A token</param>
		/// <returns>The value in the #Blob or <c>null</c> if <paramref name="token"/> is invalid</returns>
		public byte[]? ReadBlob(uint token) {
			uint rid = MDToken.ToRID(token);
			switch (MDToken.ToTable(token)) {
			case Table.Field:
				if (!TablesStream.TryReadFieldRow(rid, out var fieldRow))
					break;
				return BlobStream.Read(fieldRow.Signature);

			case Table.Method:
				if (!TablesStream.TryReadMethodRow(rid, out var methodRow))
					break;
				return BlobStream.Read(methodRow.Signature);

			case Table.MemberRef:
				if (!TablesStream.TryReadMemberRefRow(rid, out var mrRow))
					break;
				return BlobStream.Read(mrRow.Signature);

			case Table.Constant:
				if (!TablesStream.TryReadConstantRow(rid, out var constRow))
					break;
				return BlobStream.Read(constRow.Value);

			case Table.CustomAttribute:
				if (!TablesStream.TryReadCustomAttributeRow(rid, out var caRow))
					break;
				return BlobStream.Read(caRow.Value);

			case Table.FieldMarshal:
				if (!TablesStream.TryReadFieldMarshalRow(rid, out var fmRow))
					break;
				return BlobStream.Read(fmRow.NativeType);

			case Table.DeclSecurity:
				if (!TablesStream.TryReadDeclSecurityRow(rid, out var dsRow))
					break;
				return BlobStream.Read(dsRow.PermissionSet);

			case Table.StandAloneSig:
				if (!TablesStream.TryReadStandAloneSigRow(rid, out var sasRow))
					break;
				return BlobStream.Read(sasRow.Signature);

			case Table.Property:
				if (!TablesStream.TryReadPropertyRow(rid, out var propRow))
					break;
				return BlobStream.Read(propRow.Type);

			case Table.TypeSpec:
				if (!TablesStream.TryReadTypeSpecRow(rid, out var tsRow))
					break;
				return BlobStream.Read(tsRow.Signature);

			case Table.Assembly:
				if (!TablesStream.TryReadAssemblyRow(rid, out var asmRow))
					break;
				return BlobStream.Read(asmRow.PublicKey);

			case Table.AssemblyRef:
				// HashValue is also in the #Blob but the user has to read it some other way
				if (!TablesStream.TryReadAssemblyRefRow(rid, out var asmRefRow))
					break;
				return BlobStream.Read(asmRefRow.PublicKeyOrToken);

			case Table.File:
				if (!TablesStream.TryReadFileRow(rid, out var fileRow))
					break;
				return BlobStream.Read(fileRow.HashValue);

			case Table.MethodSpec:
				if (!TablesStream.TryReadMethodSpecRow(rid, out var msRow))
					break;
				return BlobStream.Read(msRow.Instantiation);
			}

			return null;
		}
	}
}
