// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Pdb.Portable;
using dnlib.IO;
using dnlib.PE;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// <see cref="Metadata"/> flags
	/// </summary>
	[Flags]
	public enum MetadataFlags : uint {
		/// <summary>
		/// No flag is set
		/// </summary>
		None = 0,

		/// <summary>
		/// Preserves all rids in the <c>TypeRef</c> table
		/// </summary>
		PreserveTypeRefRids = 1,

		/// <summary>
		/// Preserves all rids in the <c>TypeDef</c> table
		/// </summary>
		PreserveTypeDefRids = 2,

		/// <summary>
		/// Preserves all rids in the <c>Field</c> table
		/// </summary>
		PreserveFieldRids = 4,

		/// <summary>
		/// Preserves all rids in the <c>Method</c> table
		/// </summary>
		PreserveMethodRids = 8,

		/// <summary>
		/// Preserves all rids in the <c>Param</c> table
		/// </summary>
		PreserveParamRids = 0x10,

		/// <summary>
		/// Preserves all rids in the <c>MemberRef</c> table
		/// </summary>
		PreserveMemberRefRids = 0x20,

		/// <summary>
		/// Preserves all rids in the <c>StandAloneSig</c> table
		/// </summary>
		PreserveStandAloneSigRids = 0x40,

		/// <summary>
		/// Preserves all rids in the <c>Event</c> table
		/// </summary>
		PreserveEventRids = 0x80,

		/// <summary>
		/// Preserves all rids in the <c>Property</c> table
		/// </summary>
		PreservePropertyRids = 0x100,

		/// <summary>
		/// Preserves all rids in the <c>TypeSpec</c> table
		/// </summary>
		PreserveTypeSpecRids = 0x200,

		/// <summary>
		/// Preserves all rids in the <c>MethodSpec</c> table
		/// </summary>
		PreserveMethodSpecRids = 0x400,

		/// <summary>
		/// Preserves all method rids, i.e., <c>Method</c>, <c>MemberRef</c> and
		/// <c>MethodSpec</c> rids.
		/// </summary>
		PreserveAllMethodRids = PreserveMethodRids | PreserveMemberRefRids | PreserveMethodSpecRids,

		/// <summary>
		/// Preserves all rids in the following tables: <c>TypeRef</c>, <c>TypeDef</c>,
		/// <c>Field</c>, <c>Method</c>, <c>Param</c>, <c>MemberRef</c>, <c>StandAloneSig</c>,
		/// <c>Event</c>, <c>Property</c>, <c>TypeSpec</c>, <c>MethodSpec</c>
		/// </summary>
		PreserveRids =  PreserveTypeRefRids |
						PreserveTypeDefRids |
						PreserveFieldRids |
						PreserveMethodRids |
						PreserveParamRids |
						PreserveMemberRefRids |
						PreserveStandAloneSigRids |
						PreserveEventRids |
						PreservePropertyRids |
						PreserveTypeSpecRids |
						PreserveMethodSpecRids,

		/// <summary>
		/// Preserves all offsets in the #Strings heap (the original #Strings heap will be saved
		/// in the new file). Type names, field names, and other non-user strings are stored
		/// in the #Strings heap.
		/// </summary>
		PreserveStringsOffsets = 0x800,

		/// <summary>
		/// Preserves all offsets in the #US heap (the original #US heap will be saved
		/// in the new file). User strings (referenced by the ldstr instruction) are stored in
		/// the #US heap.
		/// </summary>
		PreserveUSOffsets = 0x1000,

		/// <summary>
		/// Preserves all offsets in the #Blob heap (the original #Blob heap will be saved
		/// in the new file). Custom attributes, signatures and other blobs are stored in the
		/// #Blob heap.
		/// </summary>
		PreserveBlobOffsets = 0x2000,

		/// <summary>
		/// Preserves the extra data that is present after the original signature in the #Blob
		/// heap. This extra data shouldn't be present but might be present if an obfuscator
		/// has added this extra data and is eg. using it to decrypt stuff.
		/// </summary>
		PreserveExtraSignatureData = 0x4000,

		/// <summary>
		/// Preserves as much as possible
		/// </summary>
		PreserveAll = PreserveRids | PreserveStringsOffsets | PreserveUSOffsets |
					PreserveBlobOffsets | PreserveExtraSignatureData,

		/// <summary>
		/// The original method body's max stack field should be used and a new one should not
		/// be calculated.
		/// </summary>
		KeepOldMaxStack = 0x8000,

		/// <summary>
		/// Always create the #GUID heap even if it's empty
		/// </summary>
		AlwaysCreateGuidHeap = 0x10000,

		/// <summary>
		/// Always create the #Strings heap even if it's empty
		/// </summary>
		AlwaysCreateStringsHeap = 0x20000,

		/// <summary>
		/// Always create the #US heap even if it's empty
		/// </summary>
		AlwaysCreateUSHeap = 0x40000,

		/// <summary>
		/// Always create the #Blob heap even if it's empty
		/// </summary>
		AlwaysCreateBlobHeap = 0x80000,

		/// <summary>
		/// Obsolete, it does nothing. The InterfaceImpl table is always sorted the same way Roslyn sorts it (only by
		/// the Class column, the interfaces of a type are in declaration order), see
		/// https://github.com/dotnet/runtime/blob/main/docs/design/specs/Ecma-335-Augments.md#metadata-logical-format
		/// </summary>
		[Obsolete("It does nothing, the InterfaceImpl table is always sorted the same way Roslyn sorts it")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		RoslynSortInterfaceImpl = 0x100000,

		/// <summary>
		/// Don't write method bodies
		/// </summary>
		NoMethodBodies = 0x200000,

		/// <summary>
		/// Don't write .NET resources
		/// </summary>
		NoDotNetResources = 0x400000,

		/// <summary>
		/// Don't write field data
		/// </summary>
		NoFieldData = 0x800000,

		/// <summary>
		/// Serialized type names stored in custom attributes are optimized if the types
		/// exist in the core library (eg. mscorlib/System.Private.CoreLib).
		/// Instead of storing type-name + assembly-name, only type-name is stored. This results in
		/// slightly smaller assemblies.
		/// <br/>
		/// <br/>
		/// If it's a type in the current module, the type name is optimized and no assembly name is stored in the custom attribute.
		/// <br/>
		/// <br/>
		/// This is disabled by default. It's safe to enable if the reference core assembly
		/// is the same as the runtime core assembly (eg. it's mscorlib.dll and .NET Framework,
		/// but not .NET Core / .NET Standard).
		/// </summary>
		OptimizeCustomAttributeSerializedTypeNames = 0x1000000,
	}

	/// <summary>
	/// Metadata heaps event args
	/// </summary>
	public readonly struct MetadataHeapsAddedEventArgs {
		/// <summary>
		/// Gets the metadata writer
		/// </summary>
		public Metadata Metadata { get; }

		/// <summary>
		/// Gets all heaps
		/// </summary>
		public List<IHeap> Heaps { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="metadata">Metadata writer</param>
		/// <param name="heaps">All heaps</param>
		public MetadataHeapsAddedEventArgs(Metadata metadata, List<IHeap> heaps) {
			Metadata = metadata ?? throw new ArgumentNullException(nameof(metadata));
			Heaps = heaps ?? throw new ArgumentNullException(nameof(heaps));
		}
	}

	/// <summary>
	/// <see cref="Metadata"/> options
	/// </summary>
	public sealed class MetadataOptions {
		/// <summary>
		/// Gets/sets the <see cref="MetadataHeader"/> options. This is never <c>null</c>.
		/// </summary>
		[AllowNull]
		public MetadataHeaderOptions MetadataHeaderOptions { get => field ??= new MetadataHeaderOptions(); set; }

		/// <summary>
		/// Gets/sets the debug (portable PDB) <see cref="MetadataHeader"/> options. This is never <c>null</c>.
		/// </summary>
		[AllowNull]
		public MetadataHeaderOptions DebugMetadataHeaderOptions { get => field ??= MetadataHeaderOptions.CreatePortablePdbV1_0(); set; }

		/// <summary>
		/// Gets/sets the <see cref="TablesHeap"/> options. This is never <c>null</c>.
		/// </summary>
		[AllowNull]
		public TablesHeapOptions TablesHeapOptions { get => field ??= new TablesHeapOptions(); set; }

		/// <summary>
		/// Gets/sets the debug (portable PDB) <see cref="TablesHeap"/> options. This is never <c>null</c>.
		/// </summary>
		[AllowNull]
		public TablesHeapOptions DebugTablesHeapOptions { get => field ??= TablesHeapOptions.CreatePortablePdbV1_0(); set; }

		/// <summary>
		/// Various options
		/// </summary>
		public MetadataFlags Flags;

		/// <summary>
		/// Debug (portable PDB) metadata options. Only the <see cref="MetadataFlags.AlwaysCreateStringsHeap"/>,
		/// <see cref="MetadataFlags.AlwaysCreateUSHeap"/>, <see cref="MetadataFlags.AlwaysCreateGuidHeap"/> and
		/// <see cref="MetadataFlags.AlwaysCreateBlobHeap"/> bits are used. All of them are set by default since some
		/// readers (eg. Unity's mono) fail to load portable PDB files with missing heaps.
		/// </summary>
		public MetadataFlags DebugFlags = MetadataFlags.AlwaysCreateStringsHeap | MetadataFlags.AlwaysCreateUSHeap |
			MetadataFlags.AlwaysCreateGuidHeap | MetadataFlags.AlwaysCreateBlobHeap;

		/// <summary>
		/// Extra heaps to add to the metadata. Also see <see cref="MetadataHeapsAdded"/> and <see cref="PreserveHeapOrder(ModuleDef, bool)"/>
		/// </summary>
		public List<IHeap> CustomHeaps => field ??= [];

		/// <summary>
		/// Raised after all heaps have been added. The caller can sort the list if needed
		/// </summary>
		public event EventHandler2<MetadataHeapsAddedEventArgs>? MetadataHeapsAdded;
		internal void RaiseMetadataHeapsAdded(MetadataHeapsAddedEventArgs e) => MetadataHeapsAdded?.Invoke(e.Metadata, e);

		/// <summary>
		/// Preserves the original order of heaps, and optionally adds all custom heaps to <see cref="CustomHeaps"/>.
		/// </summary>
		/// <param name="module">Original module with the heaps</param>
		/// <param name="addCustomHeaps">If true, all custom streams are added to <see cref="CustomHeaps"/></param>
		public void PreserveHeapOrder(ModuleDef? module, bool addCustomHeaps) {
			if (module is null)
				throw new ArgumentNullException(nameof(module));
			if (module is ModuleDefMD mod) {
				if (addCustomHeaps) {
					// The written module usually has compressed metadata (#~), else GetHeaps() doesn't add these heaps. If the original module has ENC metadata (#-),
					// the first heap with a known name is used, but in a module with compressed metadata the last one is
					// used. A duplicate heap that was ignored would be used instead of the heap we write, and a #- or
					// #Schema heap would also turn it into ENC metadata, so don't add them.
					bool ignoreKnownNames = !mod.Metadata.IsCompressed;
					var otherStreams = mod.Metadata.AllStreams.Where(a => a.GetType() == typeof(CustomDotNetStream) &&
						!(ignoreKnownNames && IsKnownHeapName(a.Name))).Select(a => new DataReaderHeap(a));
					CustomHeaps.AddRange(otherStreams.OfType<IHeap>());
				}
				var streamToOrder = new Dictionary<DotNetStream, int>(mod.Metadata.AllStreams.Count);
				for (int i = 0, order = 0; i < mod.Metadata.AllStreams.Count; i++) {
					var stream = mod.Metadata.AllStreams[i];
					if (stream.StartOffset == 0)
						continue;
					streamToOrder.Add(stream, order++);
				}
				var nameToOrder = new Dictionary<string, int>(mod.Metadata.AllStreams.Count, StringComparer.Ordinal);
				for (int i = 0, order = 0; i < mod.Metadata.AllStreams.Count; i++) {
					var stream = mod.Metadata.AllStreams[i];
					if (stream.StartOffset == 0)
						continue;
					bool isKnownStream = stream is BlobStream or GuidStream or
						PdbStream or StringsStream or TablesStream or USStream;
					if (!nameToOrder.ContainsKey(stream.Name) || isKnownStream)
						nameToOrder[stream.Name] = order;
					order++;
				}
				MetadataHeapsAdded += (s, e) => {
					// A stable sort (List<T>.Sort() isn't): heaps with the same order and name keep their order
					var sorted = e.Heaps.OrderBy(a => GetOrder(streamToOrder, nameToOrder, a)).ThenBy(a => a.Name, StringComparer.Ordinal).ToArray();
					e.Heaps.Clear();
					e.Heaps.AddRange(sorted);
				};
			}
		}

		static bool IsKnownHeapName(string name) =>
			name is "#~" or "#-" or "#Schema" or "#Strings" or "#US" or "#Blob" or "#GUID";

		static int GetOrder(Dictionary<DotNetStream, int> streamToOrder, Dictionary<string, int> nameToOrder, IHeap heap) {
			if (heap is DataReaderHeap drHeap && drHeap.OptionalOriginalStream is DotNetStream dnHeap && streamToOrder.TryGetValue(dnHeap, out int order))
				return order;
			if (nameToOrder.TryGetValue(heap.Name, out order))
				return order;

			return int.MaxValue;
		}

		/// <summary>
		/// Default constructor
		/// </summary>
		public MetadataOptions() {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="flags">Flags</param>
		public MetadataOptions(MetadataFlags flags) => Flags = flags;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="mdhOptions">Meta data header options</param>
		public MetadataOptions(MetadataHeaderOptions? mdhOptions) => MetadataHeaderOptions = mdhOptions;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="mdhOptions">Meta data header options</param>
		/// <param name="flags">Flags</param>
		public MetadataOptions(MetadataHeaderOptions? mdhOptions, MetadataFlags flags) {
			Flags = flags;
			MetadataHeaderOptions = mdhOptions;
		}
	}

	sealed class DataWriterContext {
		public readonly MemoryStream OutStream;
		public readonly DataWriter Writer;
		// Used by CustomAttributeWriter to create type names, it's reused like the stream
		public readonly System.Text.StringBuilder StringBuilder = new();
		public DataWriterContext() {
			OutStream = new MemoryStream();
			Writer = new DataWriter(OutStream);
		}
	}

	/// <summary>
	/// Portable PDB metadata kind
	/// </summary>
	public enum DebugMetadataKind {
		/// <summary>
		/// No debugging metadata
		/// </summary>
		None,

		/// <summary>
		/// Standalone / embedded portable PDB metadata
		/// </summary>
		Standalone,
	}

	/// <summary>
	/// Metadata writer event args
	/// </summary>
	public readonly struct MetadataWriterEventArgs {
		/// <summary>
		/// Gets the metadata writer
		/// </summary>
		public Metadata Metadata { get; }

		/// <summary>
		/// Gets the event
		/// </summary>
		public MetadataEvent Event { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="metadata">Writer</param>
		/// <param name="event">Event</param>
		public MetadataWriterEventArgs(Metadata metadata, MetadataEvent @event) {
			Metadata = metadata ?? throw new ArgumentNullException(nameof(metadata));
			Event = @event;
		}
	}

	/// <summary>
	/// Metadata writer progress event args
	/// </summary>
	public readonly struct MetadataProgressEventArgs {
		/// <summary>
		/// Gets the metadata writer
		/// </summary>
		public Metadata Metadata { get; }

		/// <summary>
		/// Gets the progress, 0.0 - 1.0
		/// </summary>
		public double Progress { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="metadata">Writer</param>
		/// <param name="progress">Progress, 0.0 - 1.0</param>
		public MetadataProgressEventArgs(Metadata metadata, double progress) {
			if (progress is < 0 or > 1)
				throw new ArgumentOutOfRangeException(nameof(progress));
			Metadata = metadata ?? throw new ArgumentNullException(nameof(metadata));
			Progress = progress;
		}
	}

	/// <summary>
	/// .NET meta data
	/// </summary>
	public abstract class Metadata : IReuseChunk, ISignatureWriterHelper, ITokenProvider, ICustomAttributeWriterHelper, IPortablePdbCustomDebugInfoWriterHelper, IWriterError2, IWriterWarning {
		/// <summary>
		/// Max length of a byte array
		/// </summary>
		internal const int MaxByteArrayLength = 0x7FFFFFC7;

		uint length;
		readonly MetadataOptions options;
		readonly MetadataErrorContext errorContext;
		readonly NormalMetadata? debugMetadata;
		// The metadata that owns this standalone debug metadata (portable PDB). Its errors and warnings go to the
		// owner, which has the user's logger and knows what's being written.
		Metadata? debugMetadataOwner;

		/// <summary>
		/// Instruction offsets of methods that are referenced by the debug info of other methods
		/// </summary>
		internal InstructionOffsetCache ExternalInstructionOffsets => field ??= new InstructionOffsetCache();
		readonly bool isStandaloneDebugMetadata;

		/// <summary>
		/// <c>true</c> if it's the metadata of a portable PDB
		/// </summary>
		internal bool IsStandaloneDebugMetadata => isStandaloneDebugMetadata;
		internal readonly ModuleDef module;
		internal readonly UniqueChunkList<ByteArrayChunk> constants;
		internal readonly MethodBodyChunks methodBodies;
		internal readonly NetResources netResources;
		internal readonly MetadataHeader metadataHeader;
		internal readonly PdbHeap pdbHeap;
		internal readonly TablesHeap tablesHeap;
		internal readonly StringsHeap stringsHeap;
		internal readonly USHeap usHeap;
		internal readonly GuidHeap guidHeap;
		internal readonly BlobHeap blobHeap;
		internal TypeDef[] allTypeDefs = null!;
		internal readonly Rows<ModuleDef> moduleDefInfos = new();
		internal readonly SortedRows<InterfaceImpl, RawInterfaceImplRow> interfaceImplInfos = new();
		internal readonly SortedRows<IHasConstant, RawConstantRow> hasConstantInfos = new();
		internal readonly SortedRows<CustomAttribute, RawCustomAttributeRow> customAttributeInfos = new();
		internal readonly SortedRows<IHasFieldMarshal, RawFieldMarshalRow> fieldMarshalInfos = new();
		internal readonly SortedRows<DeclSecurity, RawDeclSecurityRow> declSecurityInfos = new();
		internal readonly SortedRows<TypeDef, RawClassLayoutRow> classLayoutInfos = new();
		internal readonly SortedRows<FieldDef, RawFieldLayoutRow> fieldLayoutInfos = new();
		internal readonly Rows<TypeDef> eventMapInfos = new();
		internal readonly Rows<TypeDef> propertyMapInfos = new();
		internal readonly SortedRows<MethodDef, RawMethodSemanticsRow> methodSemanticsInfos = new();
		internal readonly SortedRows<MethodDef, RawMethodImplRow> methodImplInfos = new();
		internal readonly Rows<ModuleRef> moduleRefInfos = new();
		// The names of the written ModuleRefs, see AddModuleRefFiles()
		readonly HashSet<string> moduleRefNames = new(StringComparer.OrdinalIgnoreCase);
		// The ModuleRefs that code created and that are the scope of a type or a member, see AddModuleRefFiles()
		readonly HashSet<ModuleRef> newScopeModuleRefs = [];
		internal readonly SortedRows<IMemberForwarded, RawImplMapRow> implMapInfos = new();
		internal readonly SortedRows<FieldDef, RawFieldRVARow> fieldRVAInfos = new();
		internal readonly Rows<AssemblyDef> assemblyInfos = new();
		internal readonly Rows<AssemblyRef> assemblyRefInfos = new();
		internal readonly Rows<FileDef> fileDefInfos = new();
		internal readonly Rows<ExportedType> exportedTypeInfos = new();
		internal readonly Rows<Resource> manifestResourceInfos = new();
		internal readonly SortedRows<TypeDef, RawNestedClassRow> nestedClassInfos = new();
		internal readonly SortedRows<GenericParam, RawGenericParamRow> genericParamInfos = new();
		internal readonly SortedRows<GenericParamConstraint, RawGenericParamConstraintRow> genericParamConstraintInfos = new();
		internal Dictionary<MethodDef, MethodBody> methodToBody = [];
		internal readonly Dictionary<MethodDef, NativeMethodBody> methodToNativeBody = [];
		internal readonly Dictionary<EmbeddedResource, DataReaderChunk> embeddedResourceToByteArray = [];
		// Custom attributes / custom debug infos that are shared by more than one instance of the same row, and
		// the new owner rids they've been added to. See IsSharedRowInstance().
		readonly Dictionary<object, HashSet<uint>> sharedRowDataOwners = [];
		// true while custom attributes are being added, and the owners whose custom attributes are added after them
		bool addingCustomAttributes;
		Queue<PendingCustomAttributes>? pendingCustomAttributes;
		readonly Dictionary<FieldDef, ByteArrayChunk> fieldToInitialValue = [];
		// The data of the module's fields whose size isn't known. The key is the original address.
		readonly Dictionary<RVA, ByteArrayChunk> copiedFieldData = [];
		readonly Rows<PdbDocument> pdbDocumentInfos = new();
		readonly SortedRows<PdbScope, RawLocalScopeRow> localScopeInfos = new();
		readonly Rows<PdbLocal> localVariableInfos = new();
		readonly Rows<PdbConstant> localConstantInfos = new();
		readonly Rows<PdbImportScope> importScopeInfos = new();
		readonly SortedRows<PdbCustomDebugInfo, RawStateMachineMethodRow> stateMachineMethodInfos = new();
		readonly SortedRows<PdbCustomDebugInfo, RawCustomDebugInformationRow> customDebugInfos = new();
		readonly List<DataWriterContext> binaryWriterContexts = [];
		readonly List<SerializerMethodContext> serializerMethodContexts = [];

		/// <summary>
		/// Raised at various times when writing the metadata
		/// </summary>
		public event EventHandler2<MetadataWriterEventArgs>? MetadataEvent;

		/// <summary>
		/// Raised when the progress is updated
		/// </summary>
		public event EventHandler2<MetadataProgressEventArgs>? ProgressUpdated;

		/// <summary>
		/// Gets/sets the logger. If it doesn't throw on errors, see <see cref="ModuleWriterOptionsBase.Logger"/>.
		/// </summary>
		public ILogger? Logger { get; set; }

		/// <summary>
		/// Gets the module
		/// </summary>
		public ModuleDef Module => module;

		/// <summary>
		/// Gets the constants
		/// </summary>
		public UniqueChunkList<ByteArrayChunk> Constants => constants;

		/// <summary>
		/// Gets the data of the fields that must be in a writable section
		/// </summary>
		internal ChunkList<ByteArrayChunk> WritableConstants { get; } = new();

		/// <summary>
		/// Data of fields: each thread gets its own copy (it's in the TLS directory of the file). It's only used if
		/// <see cref="ThreadLocalDataError"/> is <c>null</c>.
		/// </summary>
		internal ChunkList<ByteArrayChunk> ThreadLocalConstants { get; } = new();

		/// <summary>
		/// The reason why <see cref="ThreadLocalConstants"/> can't be written or <c>null</c> if it can be written
		/// </summary>
		internal string? ThreadLocalDataError { get; set; }

		/// <summary>
		/// Gets the method body chunks
		/// </summary>
		public MethodBodyChunks MethodBodyChunks => methodBodies;

		/// <summary>
		/// Gets the .NET resources
		/// </summary>
		public NetResources NetResources => netResources;

		/// <summary>
		/// Gets the MD header
		/// </summary>
		public MetadataHeader MetadataHeader => metadataHeader;

		/// <summary>
		/// Gets the tables heap. Access to this heap is not recommended, but is useful if you
		/// want to add random table entries.
		/// </summary>
		public TablesHeap TablesHeap => tablesHeap;

		/// <summary>
		/// Gets the tables heap of the portable PDB or <c>null</c> if no portable PDB is written
		/// </summary>
		internal TablesHeap? DebugTablesHeap => debugMetadata?.tablesHeap;

		/// <summary>
		/// Gets the #Strings heap. Access to this heap is not recommended, but is useful if you
		/// want to add random strings.
		/// </summary>
		public StringsHeap StringsHeap => stringsHeap;

		/// <summary>
		/// Gets the #US heap. Access to this heap is not recommended, but is useful if
		/// you want to add random user strings.
		/// </summary>
		public USHeap USHeap => usHeap;

		/// <summary>
		/// Gets the #GUID heap. Access to this heap is not recommended, but is useful if you
		/// want to add random GUIDs.
		/// </summary>
		public GuidHeap GuidHeap => guidHeap;

		/// <summary>
		/// Gets the #Blob heap. Access to this heap is not recommended, but is useful if you
		/// want to add random blobs.
		/// </summary>
		public BlobHeap BlobHeap => blobHeap;

		/// <summary>
		/// Gets the #Pdb heap. It's only used if it's portable PDB metadata
		/// </summary>
		public PdbHeap PdbHeap => pdbHeap;

		/// <summary>
		/// Gets all exported methods
		/// </summary>
		public List<MethodDef> ExportedMethods { get; } = [];

		/// <summary>
		/// The public key that should be used instead of the one in <see cref="AssemblyDef"/>.
		/// </summary>
		internal byte[]? AssemblyPublicKey { get; set; }

		internal sealed class SortedRows<T, TRow> where T : class where TRow : struct {
			public List<Info> infos = [];
			// Only created when a rid is asked for (most tables: never, or only after they're sorted).
			// It was filled when the rows were added and again when they were sorted, and every key
			// needs the runtime's hash code of the object.
			Dictionary<T, uint>? toRid;
			bool isSorted;

			public struct Info {
				public readonly int index;
				public readonly T data;
				public /*readonly*/ TRow row;
				public Info(int index, T data, ref TRow row) {
					this.index = index;
					this.data = data;
					this.row = row;
				}
			}

			public void Add(T data, TRow row) {
				if (isSorted)
					throw new ModuleWriterException($"Adding a row after it's been sorted. Table: {row.GetType()}");
				infos.Add(new Info(infos.Count, data, ref row));
				var toRid = this.toRid;
				if (toRid is not null)
					toRid[data] = (uint)toRid.Count + 1;
			}

			Dictionary<T, uint> GetToRid() {
				var toRid = this.toRid;
				if (toRid is not null)
					return toRid;
				var infos = this.infos;
				toRid = new(infos.Count);
				if (isSorted) {
					for (int i = 0; i < infos.Count; i++)
						toRid[infos[i].data] = (uint)i + 1;
				}
				else {
					// Same values as if every row had been added to it by Add()
					for (int i = 0; i < infos.Count; i++)
						toRid[infos[i].data] = (uint)toRid.Count + 1;
				}
				return this.toRid = toRid;
			}

			public bool IsSorted => isSorted;

			public void Sort(Comparison<Info> comparison) {
				infos.Sort(CreateComparison(comparison));
				toRid = null;
				isSorted = true;
			}

			static Comparison<Info> CreateComparison(Comparison<Info> comparison) =>
				(a, b) => {
					int c = comparison(a, b);
					if (c != 0)
						return c;
					// Make sure it's a stable sort
					return a.index.CompareTo(b.index);
				};

			public uint Rid(T data) => GetToRid()[data];

			public bool TryGetRid(T data, out uint rid) {
				if (data is null) {
					rid = 0;
					return false;
				}
				return GetToRid().TryGetValue(data, out rid);
			}
		}

		/// <summary>
		/// Makes room for the rows of a module that was read from a file: the module that is written
		/// usually has about as many rows, strings, etc. It's called by the constructor.
		/// </summary>
		/// <param name="readerModule">The module that is written</param>
		private protected virtual void ReserveRows(ModuleDefMD readerModule) {
			var tables = readerModule.TablesStream;
			int methods = (int)tables.MethodTable.Rows;
			methodToBody = new(methods);
			methodBodies.Reserve(methods);
			// A guess: it doesn't know how many strings or blobs there are, only their total size
			stringsHeap.Reserve((int)(readerModule.StringsStream.StreamLength / 16));
			blobHeap.Reserve((int)(readerModule.BlobStream.StreamLength / 16));
		}

		internal sealed class Rows<T> where T : class {
			Dictionary<T, uint> dict = [];

			// Called before anything is added if the number of rows is known (the rows of the module
			// that was read): the dictionary isn't resized again and again
			public void Reserve(int capacity) {
				if (capacity > 0 && dict.Count == 0)
					dict = new(capacity);
			}

			public int Count => dict.Count;

			public bool TryGetRid(T value, out uint rid) {
				if (value is null) {
					rid = 0;
					return false;
				}
				return dict.TryGetValue(value, out rid);
			}

			public bool Exists(T value) => dict.ContainsKey(value);
			public void Add(T value, uint rid) => dict.Add(value, rid);
			public void SetRid(T value, uint rid) => dict[value] = rid;
			public Dictionary<T, uint>.KeyCollection Keys => dict.Keys;
		}

		/// <summary>
		/// Creates a <see cref="Metadata"/> instance
		/// </summary>
		/// <param name="module">Module</param>
		/// <param name="constants">Constants list</param>
		/// <param name="methodBodies">Method bodies list</param>
		/// <param name="netResources">.NET resources list</param>
		/// <param name="options">Options</param>
		/// <param name="debugKind">Debug metadata kind</param>
		/// <returns>A new <see cref="Metadata"/> instance</returns>
		public static Metadata Create(ModuleDef module, UniqueChunkList<ByteArrayChunk> constants, MethodBodyChunks methodBodies, NetResources netResources, MetadataOptions? options = null, DebugMetadataKind debugKind = DebugMetadataKind.None) {
			options ??= new MetadataOptions();
			if ((options.Flags & MetadataFlags.PreserveRids) != 0 && module is ModuleDefMD)
				return new PreserveTokensMetadata(module, constants, methodBodies, netResources, options, debugKind, false);
			return new NormalMetadata(module, constants, methodBodies, netResources, options, debugKind, false);
		}

		/// <inheritdoc/>
		public FileOffset FileOffset { get; private set; }

		/// <inheritdoc/>
		public RVA RVA { get; private set; }

		/// <summary>
		/// Gets the <see cref="MetadataFlags.PreserveTypeRefRids"/> bit
		/// </summary>
		public bool PreserveTypeRefRids => (options.Flags & MetadataFlags.PreserveTypeRefRids) != 0;

		/// <summary>
		/// Gets the <see cref="MetadataFlags.PreserveTypeDefRids"/> bit
		/// </summary>
		public bool PreserveTypeDefRids => (options.Flags & MetadataFlags.PreserveTypeDefRids) != 0;

		/// <summary>
		/// Gets the <see cref="MetadataFlags.PreserveFieldRids"/> bit
		/// </summary>
		public bool PreserveFieldRids => (options.Flags & MetadataFlags.PreserveFieldRids) != 0;

		/// <summary>
		/// Gets the <see cref="MetadataFlags.PreserveMethodRids"/> bit
		/// </summary>
		public bool PreserveMethodRids => (options.Flags & MetadataFlags.PreserveMethodRids) != 0;

		/// <summary>
		/// Gets the <see cref="MetadataFlags.PreserveParamRids"/> bit
		/// </summary>
		public bool PreserveParamRids => (options.Flags & MetadataFlags.PreserveParamRids) != 0;

		/// <summary>
		/// Gets the <see cref="MetadataFlags.PreserveMemberRefRids"/> bit
		/// </summary>
		public bool PreserveMemberRefRids => (options.Flags & MetadataFlags.PreserveMemberRefRids) != 0;

		/// <summary>
		/// Gets the <see cref="MetadataFlags.PreserveStandAloneSigRids"/> bit
		/// </summary>
		public bool PreserveStandAloneSigRids => (options.Flags & MetadataFlags.PreserveStandAloneSigRids) != 0;

		/// <summary>
		/// Gets the <see cref="MetadataFlags.PreserveEventRids"/> bit
		/// </summary>
		public bool PreserveEventRids => (options.Flags & MetadataFlags.PreserveEventRids) != 0;

		/// <summary>
		/// Gets the <see cref="MetadataFlags.PreservePropertyRids"/> bit
		/// </summary>
		public bool PreservePropertyRids => (options.Flags & MetadataFlags.PreservePropertyRids) != 0;

		/// <summary>
		/// Gets the <see cref="MetadataFlags.PreserveTypeSpecRids"/> bit
		/// </summary>
		public bool PreserveTypeSpecRids => (options.Flags & MetadataFlags.PreserveTypeSpecRids) != 0;

		/// <summary>
		/// Gets the <see cref="MetadataFlags.PreserveMethodSpecRids"/> bit
		/// </summary>
		public bool PreserveMethodSpecRids => (options.Flags & MetadataFlags.PreserveMethodSpecRids) != 0;

		/// <summary>
		/// Gets the <see cref="MetadataFlags.PreserveStringsOffsets"/> bit
		/// </summary>
		public bool PreserveStringsOffsets => (options.Flags & MetadataFlags.PreserveStringsOffsets) != 0;

		/// <summary>
		/// Gets the <see cref="MetadataFlags.PreserveUSOffsets"/> bit
		/// </summary>
		public bool PreserveUSOffsets => (options.Flags & MetadataFlags.PreserveUSOffsets) != 0;

		/// <summary>
		/// Gets the <see cref="MetadataFlags.PreserveBlobOffsets"/> bit
		/// </summary>
		public bool PreserveBlobOffsets => (options.Flags & MetadataFlags.PreserveBlobOffsets) != 0;

		/// <summary>
		/// Gets the <see cref="MetadataFlags.PreserveExtraSignatureData"/> bit
		/// </summary>
		public bool PreserveExtraSignatureData => (options.Flags & MetadataFlags.PreserveExtraSignatureData) != 0;

		/// <summary>
		/// Gets the <see cref="MetadataFlags.KeepOldMaxStack"/> bit
		/// </summary>
		public bool KeepOldMaxStack => (options.Flags & MetadataFlags.KeepOldMaxStack) != 0;

		/// <summary>
		/// Gets the <see cref="MetadataFlags.AlwaysCreateGuidHeap"/> bit
		/// </summary>
		public bool AlwaysCreateGuidHeap => (options.Flags & MetadataFlags.AlwaysCreateGuidHeap) != 0;

		/// <summary>
		/// Gets the <see cref="MetadataFlags.AlwaysCreateStringsHeap"/> bit
		/// </summary>
		public bool AlwaysCreateStringsHeap => (options.Flags & MetadataFlags.AlwaysCreateStringsHeap) != 0;

		/// <summary>
		/// Gets the <see cref="MetadataFlags.AlwaysCreateUSHeap"/> bit
		/// </summary>
		public bool AlwaysCreateUSHeap => (options.Flags & MetadataFlags.AlwaysCreateUSHeap) != 0;

		/// <summary>
		/// Gets the <see cref="MetadataFlags.AlwaysCreateBlobHeap"/> bit
		/// </summary>
		public bool AlwaysCreateBlobHeap => (options.Flags & MetadataFlags.AlwaysCreateBlobHeap) != 0;

		/// <summary>
		/// Gets the <see cref="MetadataFlags.NoMethodBodies"/> bit
		/// </summary>
		public bool NoMethodBodies => (options.Flags & MetadataFlags.NoMethodBodies) != 0;

		/// <summary>
		/// Gets the <see cref="MetadataFlags.NoDotNetResources"/> bit
		/// </summary>
		public bool NoDotNetResources => (options.Flags & MetadataFlags.NoDotNetResources) != 0;

		/// <summary>
		/// Gets the <see cref="MetadataFlags.NoFieldData"/> bit
		/// </summary>
		public bool NoFieldData => (options.Flags & MetadataFlags.NoFieldData) != 0;

		/// <summary>
		/// Gets the <see cref="MetadataFlags.OptimizeCustomAttributeSerializedTypeNames"/> bit
		/// </summary>
		public bool OptimizeCustomAttributeSerializedTypeNames => (options.Flags & MetadataFlags.OptimizeCustomAttributeSerializedTypeNames) != 0;

		/// <summary>
		/// If <c>true</c>, use the original Field RVAs. If it has no RVA, assume it's a new
		/// field value and create a new Field RVA. A field with a new value also gets a new RVA
		/// if the value can't be written over the old one, see <see cref="UpdatedFieldData"/>.
		/// </summary>
		internal bool KeepFieldRVA { get; set; }

		/// <summary>
		/// Checks whether new data can be written over the original data at an RVA. Only used if <see cref="KeepFieldRVA"/> is <c>true</c>.
		/// </summary>
		internal Func<RVA, uint, bool>? CanUpdateData { get; set; }

		/// <summary>
		/// New values of fields that must be written over the old values, with zeros after a smaller value. Only used if <see cref="KeepFieldRVA"/> is <c>true</c>.
		/// </summary>
		internal List<KeyValuePair<RVA, byte[]>> UpdatedFieldData { get; } = [];

		/// <summary>
		/// Gets the number of methods that will be written.
		/// </summary>
		protected abstract int NumberOfMethods { get; }

		internal Metadata(ModuleDef module, UniqueChunkList<ByteArrayChunk> constants, MethodBodyChunks methodBodies, NetResources netResources, MetadataOptions? options, DebugMetadataKind debugKind, bool isStandaloneDebugMetadata) {
			this.module = module;
			this.constants = constants;
			this.methodBodies = methodBodies;
			this.netResources = netResources;
			this.options = options ?? new MetadataOptions();
			metadataHeader = new MetadataHeader(isStandaloneDebugMetadata ? this.options.DebugMetadataHeaderOptions : this.options.MetadataHeaderOptions);
			if (!isStandaloneDebugMetadata)
				metadataHeader.DefaultVersionString = module.RuntimeVersion;
			tablesHeap = new TablesHeap(this, isStandaloneDebugMetadata ? this.options.DebugTablesHeapOptions : this.options.TablesHeapOptions);
			stringsHeap = new();
			stringsHeap.InvalidStringError = s => Error("String '{0}' contains a NUL byte. Strings in the #Strings heap can't contain NUL bytes.", s.String.Replace("\0", "\\0"));
			usHeap = new();
			usHeap.TooBigError = () => Error("#US heap is too big: a string's offset must be at most 0xFFFFFF. The strings that don't fit are written as empty strings.");
			guidHeap = new();
			blobHeap = new();
			pdbHeap = new();

			errorContext = new MetadataErrorContext();

			if (module is ModuleDefMD readerModule && !isStandaloneDebugMetadata)
				ReserveRows(readerModule);

			this.isStandaloneDebugMetadata = isStandaloneDebugMetadata;
			switch (debugKind) {
			case DebugMetadataKind.None:
				break;

			case DebugMetadataKind.Standalone:
				Debug2.Assert(!isStandaloneDebugMetadata);
				//TODO: Refactor this into a smaller class
				debugMetadata = new(module, constants, methodBodies, netResources, options, DebugMetadataKind.None, true);
				debugMetadata.debugMetadataOwner = this;
				break;

			default:
				throw new ArgumentOutOfRangeException(nameof(debugKind));
			}
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="module">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetRid(ModuleDef module) {
			moduleDefInfos.TryGetRid(module, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="tr">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public abstract uint GetRid(TypeRef tr);

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="td">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public abstract uint GetRid(TypeDef td);

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="fd">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public abstract uint GetRid(FieldDef fd);

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="md">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public abstract uint GetRid(MethodDef md);

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="pd">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public abstract uint GetRid(ParamDef pd);

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="ii">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetRid(InterfaceImpl ii) {
			interfaceImplInfos.TryGetRid(ii, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="mr">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public abstract uint GetRid(MemberRef mr);

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="hc">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetConstantRid(IHasConstant hc) {
			hasConstantInfos.TryGetRid(hc, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="ca">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetCustomAttributeRid(CustomAttribute ca) {
			customAttributeInfos.TryGetRid(ca, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="hfm">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetFieldMarshalRid(IHasFieldMarshal hfm) {
			fieldMarshalInfos.TryGetRid(hfm, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="ds">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetRid(DeclSecurity ds) {
			declSecurityInfos.TryGetRid(ds, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="td">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetClassLayoutRid(TypeDef td) {
			classLayoutInfos.TryGetRid(td, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="fd">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetFieldLayoutRid(FieldDef fd) {
			fieldLayoutInfos.TryGetRid(fd, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="sas">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public abstract uint GetRid(StandAloneSig sas);

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="td">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetEventMapRid(TypeDef td) {
			eventMapInfos.TryGetRid(td, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="ed">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public abstract uint GetRid(EventDef ed);

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="td">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetPropertyMapRid(TypeDef td) {
			propertyMapInfos.TryGetRid(td, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="pd">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public abstract uint GetRid(PropertyDef pd);

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="md">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetMethodSemanticsRid(MethodDef md) {
			methodSemanticsInfos.TryGetRid(md, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="mr">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetRid(ModuleRef mr) {
			moduleRefInfos.TryGetRid(mr, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="ts">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public abstract uint GetRid(TypeSpec ts);

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="mf">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetImplMapRid(IMemberForwarded mf) {
			implMapInfos.TryGetRid(mf, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="fd">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetFieldRVARid(FieldDef fd) {
			fieldRVAInfos.TryGetRid(fd, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="asm">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetRid(AssemblyDef asm) {
			assemblyInfos.TryGetRid(asm, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="asmRef">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetRid(AssemblyRef asmRef) {
			assemblyRefInfos.TryGetRid(asmRef, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="fd">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetRid(FileDef fd) {
			fileDefInfos.TryGetRid(fd, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="et">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetRid(ExportedType et) {
			exportedTypeInfos.TryGetRid(et, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="resource">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetManifestResourceRid(Resource resource) {
			manifestResourceInfos.TryGetRid(resource, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="td">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetNestedClassRid(TypeDef td) {
			nestedClassInfos.TryGetRid(td, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="gp">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetRid(GenericParam gp) {
			genericParamInfos.TryGetRid(gp, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="ms">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public abstract uint GetRid(MethodSpec ms);

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="gpc">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetRid(GenericParamConstraint gpc) {
			genericParamConstraintInfos.TryGetRid(gpc, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="doc">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetRid(PdbDocument doc) {
			if (debugMetadata is null)
				return 0;
			debugMetadata.pdbDocumentInfos.TryGetRid(doc, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="scope">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetRid(PdbScope scope) {
			if (debugMetadata is null)
				return 0;
			debugMetadata.localScopeInfos.TryGetRid(scope, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="local">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetRid(PdbLocal local) {
			if (debugMetadata is null)
				return 0;
			debugMetadata.localVariableInfos.TryGetRid(local, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="constant">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetRid(PdbConstant constant) {
			if (debugMetadata is null)
				return 0;

			debugMetadata.localConstantInfos.TryGetRid(constant, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="importScope">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetRid(PdbImportScope importScope) {
			if (debugMetadata is null)
				return 0;
			debugMetadata.importScopeInfos.TryGetRid(importScope, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="asyncMethod">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetStateMachineMethodRid(PdbAsyncMethodCustomDebugInfo asyncMethod) {
			if (debugMetadata is null)
				return 0;
			debugMetadata.stateMachineMethodInfos.TryGetRid(asyncMethod, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="iteratorMethod">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetStateMachineMethodRid(PdbIteratorMethodCustomDebugInfo iteratorMethod) {
			if (debugMetadata is null)
				return 0;
			debugMetadata.stateMachineMethodInfos.TryGetRid(iteratorMethod, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the new rid
		/// </summary>
		/// <param name="cdi">Value</param>
		/// <returns>Its new rid or <c>0</c></returns>
		public uint GetCustomDebugInfoRid(PdbCustomDebugInfo cdi) {
			if (debugMetadata is null)
				return 0;
			debugMetadata.customDebugInfos.TryGetRid(cdi, out uint rid);
			return rid;
		}

		/// <summary>
		/// Gets the <see cref="MethodBody"/>
		/// </summary>
		/// <param name="md">Method</param>
		/// <returns>The <see cref="MethodBody"/> or <c>null</c> if <paramref name="md"/> is
		/// <c>null</c> or not a method defined in this module.</returns>
		public MethodBody? GetMethodBody(MethodDef? md) {
			if (md is null)
				return null;
			methodToBody.TryGetValue(md, out var mb);
			return mb;
		}

		/// <summary>
		/// Gets a method's local variable signature token
		/// </summary>
		/// <param name="md">Method</param>
		/// <returns>Locals sig token or <c>0</c></returns>
		public uint GetLocalVarSigToken(MethodDef? md) => GetMethodBody(md)?.LocalVarSigTok ?? 0;

		/// <summary>
		/// Gets the <see cref="DataReaderChunk"/> where the resource data will be stored
		/// </summary>
		/// <param name="er">Embedded resource</param>
		/// <returns>A <see cref="DataReaderChunk"/> instance or <c>null</c> if <paramref name="er"/>
		/// is invalid</returns>
		public DataReaderChunk? GetChunk(EmbeddedResource? er) {
			if (er is null)
				return null;
			embeddedResourceToByteArray.TryGetValue(er, out var chunk);
			return chunk;
		}

		/// <summary>
		/// Gets the <see cref="ByteArrayChunk"/> where the initial value is stored
		/// </summary>
		/// <param name="fd">Field</param>
		/// <returns>A <see cref="ByteArrayChunk"/> instance or <c>null</c> if <paramref name="fd"/>
		/// is invalid</returns>
		public ByteArrayChunk? GetInitialValueChunk(FieldDef? fd) {
			if (fd is null)
				return null;
			fieldToInitialValue.TryGetValue(fd, out var chunk);
			return chunk;
		}

		/// <summary>
		/// All fields whose data is written to a new location
		/// </summary>
		internal IEnumerable<KeyValuePair<FieldDef, ByteArrayChunk>> FieldInitialValues => fieldToInitialValue;

		ILogger GetLogger() => Logger ?? DummyLogger.ThrowModuleWriterExceptionOnErrorInstance;

		/// <summary>
		/// Called when an error is detected
		/// </summary>
		/// <param name="message">Error message</param>
		/// <param name="args">Optional message arguments</param>
		protected void Error(string message, params object?[] args) {
			if (debugMetadataOwner is not null) {
				debugMetadataOwner.Error(message, args);
				return;
			}
			if (isCreatingPreservedRow) {
				preservedRowError ??= args.Length == 0 ? message : string.Format(CultureInfo.InvariantCulture, message, args);
				return;
			}
			if (isAddingUnusedAttributes) {
				hasUnusedAttributeError = true;
				Warning(message, args);
				return;
			}
			errorContext.Append("Error", ref message, ref args);
			GetLogger().Log(this, LoggerEvent.Error, message, args);
		}

		// true while the columns of a row are created that is written because its table's rids are preserved. It's possible
		// that nothing uses it, so Error() only stores the first error, see PreserveTokensMetadata.BeginRowColumns().
		private protected bool isCreatingPreservedRow;
		private protected string? preservedRowError;

		/// <summary>
		/// Called to warn of something
		/// </summary>
		/// <param name="message">Warning message</param>
		/// <param name="args">Optional message arguments</param>
		protected void Warning(string message, params object?[] args) {
			if (debugMetadataOwner is not null) {
				debugMetadataOwner.Warning(message, args);
				return;
			}
			errorContext.Append("Warning", ref message, ref args);
			GetLogger().Log(this, LoggerEvent.Warning, message, args);
		}

		/// <summary>
		/// Raises <see cref="MetadataEvent"/>
		/// </summary>
		/// <param name="evt">Event</param>
		protected void OnMetadataEvent(MetadataEvent evt) {
			errorContext.Event = evt;
			RaiseProgress(evt, 0);
			MetadataEvent?.Invoke(this, new MetadataWriterEventArgs(this, evt));
		}

#pragma warning disable IDE0300 // The compiler checks the number of elements
		static readonly double[] eventToProgress = new double[(int)Writer.MetadataEvent.EndCreateTables - (int)Writer.MetadataEvent.BeginCreateTables + 1 + 1] {
			0,					// BeginCreateTables
			0.00134240009466231,// AllocateTypeDefRids
			0.00257484711254305,// AllocateMemberDefRids
			0.0762721800615359,	// MemberDefRidsAllocated
			0.196633787905108,	// MemberDefsInitialized
			0.207788892253819,	// BeforeSortTables
			0.270543867900699,	// MostTablesSorted
			0.451478814851716,	// MemberDefCustomAttributesWritten
			0.451478949929206,	// BeginAddResources
			0.454664752528583,	// EndAddResources
			0.454664887606073,	// BeginWriteMethodBodies
			0.992591810143725,	// EndWriteMethodBodies
			0.999984331011171,	// OnAllTablesSorted
			1,					// EndCreateTables
			1,// An extra one so we can get the next base progress without checking the index
		};
#pragma warning restore IDE0300

		/// <summary>
		/// Raises the progress event
		/// </summary>
		/// <param name="evt">Base event</param>
		/// <param name="subProgress">Sub progress</param>
		protected void RaiseProgress(MetadataEvent evt, double subProgress) {
			subProgress = Math.Min(1, Math.Max(0, subProgress));
			var baseProgress = eventToProgress[(int)evt];
			var nextProgress = eventToProgress[(int)evt + 1];
			var progress = baseProgress + (nextProgress - baseProgress) * subProgress;
			progress = Math.Min(1, Math.Max(0, progress));
			ProgressUpdated?.Invoke(this, new MetadataProgressEventArgs(this, progress));
		}

		/// <summary>
		/// Creates the .NET metadata tables
		/// </summary>
		public void CreateTables() {
			OnMetadataEvent(Writer.MetadataEvent.BeginCreateTables);

			if (module.Types.Count == 0 || module.Types[0] is null)
				Error("Missing global <Module> type");
			else if (IsGlobalTypeReplaced(module.Types[0]))
				Warning("The first type in ModuleDef.Types is '{0}' but it should be the global type (<Module>). The runtime uses the first type as the global type: '{0}' can't be used, and <Module>'s methods aren't global methods.", module.Types[0]);

			if (module is ModuleDefMD moduleDefMD) {
				if (PreserveStringsOffsets)
					stringsHeap.Populate(moduleDefMD.StringsStream);
				if (PreserveUSOffsets)
					usHeap.Populate(moduleDefMD.USStream);
				if (PreserveBlobOffsets)
					blobHeap.Populate(moduleDefMD.BlobStream);
			}

			Create();
		}

		// The global type can have any name (obfuscators rename it), so the name alone is only enough if it's the right one
		bool IsGlobalTypeReplaced(TypeDef firstType) {
			if (firstType.Name == "<Module>")
				return false;
			if (module is ModuleDefMD mod)
				return mod.ResolveTypeDef(1) != firstType;
			var types = module.Types;
			for (int i = 1; i < types.Count; i++) {
				if (types[i] is TypeDef type && type.Name == "<Module>" && UTF8String.IsNullOrEmpty(type.Namespace))
					return true;
			}
			return false;
		}

		/// <summary>
		/// Checks whether it's the native body that the method had when it was read. Its RVA is only valid in the file of its module.
		/// The user could've added native code to the new file and created a new body.
		/// </summary>
		internal static bool IsOriginalNativeBody(MethodDef method, NativeMethodBody nativeBody) =>
			method is MethodDefMD { ReaderModule: var readerModule, OrigRid: var origRid } &&
			nativeBody.RVA != 0 && readerModule.TablesStream.TryReadMethodRow(origRid, out var row) && row.RVA == (uint)nativeBody.RVA;

		/// <summary>
		/// Updates each <c>Method</c> row's <c>RVA</c> column if it has any code
		/// </summary>
		void UpdateMethodRvas() {
			foreach (var kv in methodToBody) {
				var method = kv.Key;
				var body = kv.Value;
				uint rid = GetRid(method);
				var row = tablesHeap.MethodTable[rid];
				row = new RawMethodRow((uint)body.RVA, row.ImplFlags, row.Flags, row.Name, row.Signature, row.ParamList);
				tablesHeap.MethodTable[rid] = row;
			}
			foreach (var kv in methodToNativeBody) {
				var method = kv.Key;
				var body = kv.Value;
				uint rid = GetRid(method);
				var row = tablesHeap.MethodTable[rid];
				row = new RawMethodRow((uint)body.RVA, row.ImplFlags, row.Flags, row.Name, row.Signature, row.ParamList);
				tablesHeap.MethodTable[rid] = row;
			}
		}

		/// <summary>
		/// Updates the <c>FieldRVA</c> rows
		/// </summary>
		void UpdateFieldRvas() {
			foreach (var kv in fieldToInitialValue) {
				var field = kv.Key;
				var iv = kv.Value;
				uint rid = fieldRVAInfos.Rid(field);
				var row = tablesHeap.FieldRVATable[rid];
				row = new RawFieldRVARow((uint)iv.RVA, row.Field);
				tablesHeap.FieldRVATable[rid] = row;
			}
		}

		void Create() {
			Debug2.Assert(!isStandaloneDebugMetadata);
			Initialize();
			allTypeDefs = GetAllTypeDefs();
			OnMetadataEvent(Writer.MetadataEvent.AllocateTypeDefRids);
			AllocateTypeDefRids();
			OnMetadataEvent(Writer.MetadataEvent.AllocateMemberDefRids);
			AllocateMemberDefRids();
			OnMetadataEvent(Writer.MetadataEvent.MemberDefRidsAllocated);

			AddModule(module);
			AddPdbDocuments();
			InitializeMethodDebugInformation();
			InitializeTypeDefsAndMemberDefs();
			OnMetadataEvent(Writer.MetadataEvent.MemberDefsInitialized);

			InitializeVTableFixups();

			AddExportedTypes();
			InitializeEntryPoint();
			// Only the manifest module has the Assembly row, the other modules of the assembly are its files
			if (module.IsManifestModule)
				AddAssembly(module.Assembly, AssemblyPublicKey);

			OnMetadataEvent(Writer.MetadataEvent.BeforeSortTables);
			SortTables();
			InitializeGenericParamConstraintTable();
			OnMetadataEvent(Writer.MetadataEvent.MostTablesSorted);

			WriteTypeDefAndMemberDefCustomAttributesAndCustomDebugInfos();
			OnMetadataEvent(Writer.MetadataEvent.MemberDefCustomAttributesWritten);

			OnMetadataEvent(Writer.MetadataEvent.BeginAddResources);
			AddResources(module.Resources);
			OnMetadataEvent(Writer.MetadataEvent.EndAddResources);

			OnMetadataEvent(Writer.MetadataEvent.BeginWriteMethodBodies);
			WriteMethodBodies();
			OnMetadataEvent(Writer.MetadataEvent.EndWriteMethodBodies);

			// After the method bodies (they can add ModuleRefs), before the custom attributes are sorted
			AddNetModuleAssemblyAttributes();
			AddModuleRefFiles();
			AddWinMDCorLibReference();

			BeforeSortingCustomAttributes();
			InitializeCustomAttributeAndCustomDebugInfoTables();
			OnMetadataEvent(Writer.MetadataEvent.OnAllTablesSorted);

			CheckTableSizes(tablesHeap);
			CheckListColumns();
			if (debugMetadata is not null) {
				CheckTableSizes(debugMetadata.tablesHeap);
				CheckLocalScopeListColumns(debugMetadata.tablesHeap);
			}

			EverythingInitialized();
			OnMetadataEvent(Writer.MetadataEvent.EndCreateTables);
		}

		/// <summary>
		/// A token has 24 bits for the rid, so a table can't have more rows than this. A bigger rid would
		/// silently be a token of another row (<see cref="MDToken"/> only keeps the low 24 bits).
		/// </summary>
		const uint MaxTableRows = 0x00FFFFFF;

		void CheckTableSizes(TablesHeap tables) {
			foreach (var table in tables.Tables) {
				if ((uint)table.Rows > MaxTableRows)
					Error("Table {0} has too many rows: {1} (0x{1:X}), max is 0x{2:X}. Tokens of the rows after that would be tokens of other rows.", table.Table, (uint)table.Rows, MaxTableRows);
			}
		}

		/// <summary>
		/// An empty list at the end of a table has the rid after the table's last row (see <see cref="ColumnInfo.WriteList24"/>).
		/// If the table has exactly 0xFFFF rows, the column has 2 bytes and it's written as 0. The runtime and
		/// System.Reflection.Metadata then read the previous type or method with a wrong list. The runtime reads the tables of
		/// an ENC (<c>#-</c>) stream with other code, and 0 is the end of the table there.
		/// </summary>
		void CheckListColumns() {
			if (tablesHeap.IsENC)
				return;
			var types = tablesHeap.TypeDefTable;
			if (types.Rows > 0) {
				var lastType = types[(uint)types.Rows];
				CheckListColumn(tablesHeap.FieldTable, lastType.FieldList, "type");
				CheckListColumn(tablesHeap.MethodTable, lastType.MethodList, "type");
			}
			if (tablesHeap.MethodTable.Rows > 0)
				CheckListColumn(tablesHeap.ParamTable, tablesHeap.MethodTable[(uint)tablesHeap.MethodTable.Rows].ParamList, "method");
		}

		// The same rid in the LocalScope table of a portable PDB. It's only a warning, the module can be used.
		void CheckLocalScopeListColumns(TablesHeap tables) {
			if (tables.IsENC || (tables.LocalVariableTable.Rows != 0xFFFF && tables.LocalConstantTable.Rows != 0xFFFF))
				return;
			var scopes = tables.LocalScopeTable;
			for (uint rid = 1; rid <= (uint)scopes.Rows; rid++) {
				var row = scopes[rid];
				bool isVariable = tables.LocalVariableTable.Rows == 0xFFFF && row.VariableList > 0xFFFF;
				if (isVariable || (tables.LocalConstantTable.Rows == 0xFFFF && row.ConstantList > 0xFFFF)) {
					Warning("The portable PDB has 0xFFFF {0} and the last scope has none of them. Other readers can read the wrong {0} of the scope before it.", isVariable ? "locals" : "constants");
					return;
				}
			}
		}

		void CheckListColumn(IMDTable table, uint lastList, string owner) {
			if (table.Rows == 0xFFFF && lastList > 0xFFFF)
				Error("Table {0} has 0xFFFF rows and the last {1} has none of them. The runtime can't read such a file. Add or remove a row, or set TablesHeapOptions.UseENC to true.", table.Table, owner);
		}

		/// <summary>
		/// Initializes all <c>TypeDef</c>, <c>Field</c>, <c>Method</c>, <c>Event</c>,
		/// <c>Property</c> and <c>Param</c> rows. Other tables that are related to these six
		/// tables are also updated. No custom attributes are written yet, though. Method bodies
		/// aren't written either.
		/// </summary>
		void InitializeTypeDefsAndMemberDefs() {
			int count;
			int numTypes = allTypeDefs.Length;
			int typeNum = 0;
			int notifyNum = 0;
			const int numNotifyEvents = 5;
			int notifyAfter = numTypes / numNotifyEvents;

			foreach (var type in allTypeDefs) {
				using var _ = errorContext.SetSource(type);

				if (typeNum++ == notifyAfter && notifyNum < numNotifyEvents) {
					RaiseProgress(Writer.MetadataEvent.MemberDefRidsAllocated, (double)typeNum / numTypes);
					notifyNum++;
					notifyAfter = (int)((double)numTypes / numNotifyEvents * (notifyNum + 1));
				}

				if (type is null) {
					Error("TypeDef is null");
					continue;
				}
				uint typeRid = GetRid(type);
				var typeRow = tablesHeap.TypeDefTable[typeRid];
				typeRow = new RawTypeDefRow((uint)type.Attributes, stringsHeap.Add(type.Name), stringsHeap.Add(type.Namespace), type.BaseType is null ? 0 : AddTypeDefOrRef(type.BaseType), typeRow.FieldList, typeRow.MethodList);
				tablesHeap.TypeDefTable[typeRid] = typeRow;
				// Has*: the list of a type or method that was read from a file isn't created if it's empty
				if (type.HasGenericParameters)
					AddGenericParams(new MDToken(Table.TypeDef, typeRid), type.GenericParameters);
				if (type.HasDeclSecurities)
					AddDeclSecurities(new MDToken(Table.TypeDef, typeRid), type.DeclSecurities);
				// HasSecurity without security attributes isn't checked: compilers set the flag if the type or method has a
				// SuppressUnmanagedCodeSecurityAttribute
				if (!type.HasSecurity && type.HasDeclSecurities)
					CheckFlag(type, false, true, (uint)TypeAttributes.HasSecurity, "HasSecurity", FlagData.DeclSecurities);
				AddInterfaceImpls(typeRid, type.Interfaces);
				AddClassLayout(type);
				AddNestedType(type, type.DeclaringType);
				CheckVisibility(type);

				var fields = type.Fields;
				count = fields.Count;
				for (int i = 0; i < count; i++) {
					var field = fields[i];
					if (field is null) {
						Error("Field is null");
						continue;
					}
					using var __ = errorContext.SetSource(field);
					uint rid = GetRid(field);
					var row = new RawFieldRow((ushort)field.Attributes, stringsHeap.Add(field.Name), GetSignature(field.FieldSig));
					tablesHeap.FieldTable[rid] = row;
					AddFieldLayout(field);
					AddFieldMarshal(new MDToken(Table.Field, rid), field);
					AddFieldRVA(field);
					AddImplMap(new MDToken(Table.Field, rid), field);
					AddConstant(new MDToken(Table.Field, rid), field);
					CheckFlag(field, field.HasFieldMarshal, field.MarshalType is not null, (uint)FieldAttributes.HasFieldMarshal, "HasFieldMarshal", FlagData.MarshalType);
					CheckFlag(field, field.HasDefault, field.Constant is not null, (uint)FieldAttributes.HasDefault, "HasDefault", FlagData.Constant);
				}

				var methods = type.Methods;
				count = methods.Count;
				for (int i = 0; i < count; i++) {
					var method = methods[i];
					if (method is null) {
						Error("Method is null");
						continue;
					}
					using var __ = errorContext.SetSource(method);
					if (method.ExportInfo is not null)
						ExportedMethods.Add(method);
					uint rid = GetRid(method);
					var row = tablesHeap.MethodTable[rid];
					row = new RawMethodRow(row.RVA, (ushort)method.ImplAttributes, (ushort)method.Attributes, stringsHeap.Add(method.Name), GetSignature(method.MethodSig), row.ParamList);
					tablesHeap.MethodTable[rid] = row;
					if (method.HasGenericParameters)
						AddGenericParams(new MDToken(Table.Method, rid), method.GenericParameters);
					if (method.HasDeclSecurities)
						AddDeclSecurities(new MDToken(Table.Method, rid), method.DeclSecurities);
					if (!method.HasSecurity && method.HasDeclSecurities)
						CheckFlag(method, false, true, (uint)MethodAttributes.HasSecurity, "HasSecurity", FlagData.DeclSecurities);
					AddImplMap(new MDToken(Table.Method, rid), method);
					CheckFlag(method, method.IsPinvokeImpl, method.ImplMap is not null, (uint)MethodAttributes.PinvokeImpl, "PinvokeImpl", FlagData.ImplMap);
					AddMethodImpls(method, method.Overrides);
					var paramDefs = method.ParamDefs;
					int count2 = paramDefs.Count;
					for (int j = 0; j < count2; j++) {
						var pd = paramDefs[j];
						if (pd is null) {
							Error("Param is null");
							continue;
						}
						uint pdRid = GetRid(pd);
						var pdRow = new RawParamRow((ushort)pd.Attributes, pd.Sequence, stringsHeap.Add(pd.Name));
						tablesHeap.ParamTable[pdRid] = pdRow;
						AddConstant(new MDToken(Table.Param, pdRid), pd);
						AddFieldMarshal(new MDToken(Table.Param, pdRid), pd);
						CheckFlag(pd, pd.HasDefault, pd.Constant is not null, (uint)ParamAttributes.HasDefault, "HasDefault", FlagData.Constant);
						CheckFlag(pd, pd.HasFieldMarshal, pd.MarshalType is not null, (uint)ParamAttributes.HasFieldMarshal, "HasFieldMarshal", FlagData.MarshalType);
					}
				}

				var events = type.Events;
				count = events.Count;
				for (int i = 0; i < count; i++) {
					var evt = events[i];
					if (evt is null) {
						Error("Event is null");
						continue;
					}
					using var __ = errorContext.SetSource(evt);
					uint rid = GetRid(evt);
					var row = new RawEventRow((ushort)evt.Attributes, stringsHeap.Add(evt.Name),
						// The type is optional
						evt.EventType is null ? 0 : AddTypeDefOrRef(evt.EventType));
					tablesHeap.EventTable[rid] = row;
					AddMethodSemantics(evt);
				}

				var properties = type.Properties;
				count = properties.Count;
				for (int i = 0; i < count; i++) {
					var prop = properties[i];
					if (prop is null) {
						Error("Property is null");
						continue;
					}
					using var __ = errorContext.SetSource(prop);
					uint rid = GetRid(prop);
					var row = new RawPropertyRow((ushort)prop.Attributes, stringsHeap.Add(prop.Name), GetSignature(prop.PropertySig));
					tablesHeap.PropertyTable[rid] = row;
					AddConstant(new MDToken(Table.Property, rid), prop);
					CheckFlag(prop, prop.HasDefault, prop.Constant is not null, (uint)PropertyAttributes.HasDefault, "HasDefault", FlagData.Constant);
					AddMethodSemantics(prop);
				}
			}
		}

		// The data that a flag is for. The names are the names of the properties, they're in the warnings.
		enum FlagData {
			DeclSecurities,
			MarshalType,
			Constant,
			ImplMap,
			InitialValue,
		}

		// The runtime only looks for some data if the owner has a flag (.NET Framework doesn't check a security demand if
		// HasSecurity isn't set), and can fail if there's a flag but no data. Setting one of them doesn't change the other.
		void CheckFlag(IMDTokenProvider member, bool hasFlag, bool hasData, uint flag, string flagName, FlagData data) {
			if (hasFlag == hasData)
				return;
			// No warning if the member was already like that in its file
			var mod = member switch {
				TypeDefMD type => type.ReaderModule,
				FieldDefMD field => field.ReaderModule,
				MethodDefMD method => method.ReaderModule,
				ParamDefMD parameter => parameter.ReaderModule,
				PropertyDefMD property => property.ReaderModule,
				_ => null,
			};
			if (mod is not null) {
				var token = new MDToken(member.MDToken.Table, ((IMDTokenProviderMD)member).OrigRid);
				if ((GetOriginalFlags(mod, token) & flag) != 0 == hasFlag && HasOriginalData(mod, token, data) == hasData)
					return;
			}
			object memberName = member is ParamDef param ? param.Name : member;
			if (hasFlag)
				Warning("{0} '{1}' has the {2} flag but no {3}. The runtime can fail to use it: clear the flag or set {3}.", member.MDToken.Table, memberName, flagName, data);
			else
				Warning("{0} '{1}' has {3} but not the {2} flag. The runtime can ignore the data: set the flag.", member.MDToken.Table, memberName, flagName, data);
		}

		// The runtime can't load a type if its visibility isn't the one of a nested or non-nested type. Moving a type doesn't
		// change its visibility.
		void CheckVisibility(TypeDef type) {
			bool isNested = type.DeclaringType is not null;
			if (IsNestedVisibility((uint)type.Attributes) == isNested)
				return;
			// No warning if the file was already like that
			if (type is TypeDefMD typeMD && IsNestedVisibility(GetOriginalFlags(typeMD.ReaderModule, new MDToken(Table.TypeDef, typeMD.OrigRid))) != isNested &&
				typeMD.ReaderModule.Metadata.GetNestedClassRid(typeMD.OrigRid) != 0 == isNested)
				return;
			Warning("Type '{0}' is {1} but its visibility is {2}. The runtime can't load it: set TypeDef.Visibility.", type, isNested ? "nested" : "not nested", type.Visibility);
		}

		static bool IsNestedVisibility(uint attributes) => (attributes & (uint)TypeAttributes.VisibilityMask) > (uint)TypeAttributes.Public;

		static uint GetOriginalFlags(ModuleDefMD mod, MDToken token) {
			var tables = mod.TablesStream;
			return token.Table switch {
				Table.TypeDef => tables.TryReadTypeDefRow(token.Rid, out var row) ? row.Flags : 0,
				Table.Field => tables.TryReadFieldRow(token.Rid, out var row) ? row.Flags : 0U,
				Table.Method => tables.TryReadMethodRow(token.Rid, out var row) ? row.Flags : 0U,
				Table.Param => tables.TryReadParamRow(token.Rid, out var row) ? row.Flags : 0U,
				Table.Property => tables.TryReadPropertyRow(token.Rid, out var row) ? row.PropFlags : 0U,
				_ => 0,
			};
		}

		static bool HasOriginalData(ModuleDefMD mod, MDToken token, FlagData data) =>
			data switch {
				FlagData.DeclSecurities => mod.Metadata.GetDeclSecurityRidList(token.Table, token.Rid).Count != 0,
				FlagData.MarshalType => mod.Metadata.GetFieldMarshalRid(token.Table, token.Rid) != 0,
				FlagData.Constant => mod.Metadata.GetConstantRid(token.Table, token.Rid) != 0,
				FlagData.ImplMap => mod.Metadata.GetImplMapRid(token.Table, token.Rid) != 0,
				FlagData.InitialValue => mod.Metadata.GetFieldRVARid(token.Rid) != 0,
				_ => throw new InvalidOperationException(),
			};

		/// <summary>
		/// Writes <c>TypeDef</c>, <c>Field</c>, <c>Method</c>, <c>Event</c>,
		/// <c>Property</c> and <c>Param</c> custom attributes and custom debug infos.
		/// </summary>
		void WriteTypeDefAndMemberDefCustomAttributesAndCustomDebugInfos() {
			int count;
			int numTypes = allTypeDefs.Length;
			int typeNum = 0;
			int notifyNum = 0;
			const int numNotifyEvents = 5;
			int notifyAfter = numTypes / numNotifyEvents;

			uint rid;
			foreach (var type in allTypeDefs) {
				using var _ = errorContext.SetSource(type);

				if (typeNum++ == notifyAfter && notifyNum < numNotifyEvents) {
					RaiseProgress(Writer.MetadataEvent.MostTablesSorted, (double)typeNum / numTypes);
					notifyNum++;
					notifyAfter = (int)((double)numTypes / numNotifyEvents * (notifyNum + 1));
				}

				if (type is null)
					continue;
				if (type.HasCustomAttributes || (HasDebugMetadata && type.HasCustomDebugInfos)) {
					rid = GetRid(type);
					AddCustomAttributes(Table.TypeDef, rid, type);
					AddCustomDebugInformationList(Table.TypeDef, rid, type);
				}

				var fields = type.Fields;
				count = fields.Count;
				for (int i = 0; i < count; i++) {
					var field = fields[i];
					if (field is null)
						continue;
					if (field.HasCustomAttributes || (HasDebugMetadata && field.HasCustomDebugInfos)) {
						rid = GetRid(field);
						AddCustomAttributes(Table.Field, rid, field);
						AddCustomDebugInformationList(Table.Field, rid, field);
					}
				}

				var methods = type.Methods;
				count = methods.Count;
				for (int i = 0; i < count; i++) {
					var method = methods[i];
					if (method is null)
						continue;
					using var __ = errorContext.SetSource(method);
					if (method.HasCustomAttributes) {
						rid = GetRid(method);
						AddCustomAttributes(Table.Method, rid, method);
						// Method custom debug info is added later when writing method bodies
					}
					var paramDefs = method.ParamDefs;
					int count2 = paramDefs.Count;
					for (int j = 0; j < count2; j++) {
						var pd = paramDefs[j];
						if (pd is null)
							continue;
						if (pd.HasCustomAttributes || (HasDebugMetadata && pd.HasCustomDebugInfos)) {
							rid = GetRid(pd);
							AddCustomAttributes(Table.Param, rid, pd);
							AddCustomDebugInformationList(Table.Param, rid, pd);
						}
					}
				}
				var events = type.Events;
				count = events.Count;
				for (int i = 0; i < count; i++) {
					var evt = events[i];
					if (evt is null)
						continue;
					if (evt.HasCustomAttributes || (HasDebugMetadata && evt.HasCustomDebugInfos)) {
						rid = GetRid(evt);
						AddCustomAttributes(Table.Event, rid, evt);
						AddCustomDebugInformationList(Table.Event, rid, evt);
					}
				}
				var properties = type.Properties;
				count = properties.Count;
				for (int i = 0; i < count; i++) {
					var prop = properties[i];
					if (prop is null)
						continue;
					if (prop.HasCustomAttributes || (HasDebugMetadata && prop.HasCustomDebugInfos)) {
						rid = GetRid(prop);
						AddCustomAttributes(Table.Property, rid, prop);
						AddCustomDebugInformationList(Table.Property, rid, prop);
					}
				}
			}
		}

		/// <summary>
		/// Adds the tokens of all methods in all vtables, if any
		/// </summary>
		void InitializeVTableFixups() {
			var fixups = module.VTableFixups;
			if (fixups is null || fixups.VTables.Count == 0)
				return;

			using var _ = errorContext.SetSource("vtable fixups");
			foreach (var vtable in fixups) {
				if (vtable is null) {
					Error("VTable is null");
					continue;
				}
				foreach (var method in vtable) {
					if (method is null)
						continue;
					AddMDTokenProvider(method);
				}
			}
		}

		void AddExportedTypes() {
			using var _ = errorContext.SetSource("exported types");
			var exportedTypes = module.ExportedTypes;

			var nestedTypeDict = new Dictionary<ExportedType, List<ExportedType>>();
			for (var i = 0; i < exportedTypes.Count; i++) {
				var exportedType = exportedTypes[i];
				if (exportedType is null) {
					Error("ExportedType is null");
					continue;
				}
				if (exportedType.Implementation is not ExportedType decl)
					continue;
				if (!nestedTypeDict.TryGetValue(decl, out var nestedTypes))
					nestedTypes = nestedTypeDict[decl] = [];
				nestedTypes.Add(exportedType);
			}

			var sortedTypes = new List<ExportedType>(exportedTypes.Count);
			var visited = new Dictionary<ExportedType, bool>();
			var stack = new Stack<IEnumerator<ExportedType>>();
			try {
				stack.Push(exportedTypes.GetEnumerator());
				while (stack.Count > 0) {
					var enumerator = stack.Peek();
					if (!enumerator.MoveNext()) {
						stack.Pop().Dispose();
						continue;
					}
					var type = enumerator.Current;
					if (type is null || visited.ContainsKey(type))
						continue;
					visited[type] = true;
					sortedTypes.Add(type);
					if (nestedTypeDict.TryGetValue(type, out var nested) && nested.Count > 0)
						stack.Push(nested.GetEnumerator());
				}
			}
			finally {
				while (stack.Count > 0)
					stack.Pop().Dispose();
			}

			int count = sortedTypes.Count;
			for (int i = 0; i < count; i++)
				AddExportedType(sortedTypes[i]);
		}

		/// <summary>
		/// A netmodule has no <c>Assembly</c> row, so compilers write the attributes of the assembly as the custom attributes
		/// of <c>TypeRef</c>s that nothing references (<c>AssemblyAttributesGoHere</c>, <c>AssemblyAttributesGoHereM</c>, etc).
		/// The compiler or linker that creates the assembly copies them.
		/// </summary>
		void AddNetModuleAssemblyAttributes() {
			if (module is not ModuleDefMD mod || module.IsManifestModule)
				return;
			using var _ = errorContext.SetSource("assembly attributes of a netmodule");
			// The module works without these rows, so it's not an error if an attribute can't be written, eg. because its type
			// was removed
			isAddingUnusedAttributes = true;
			uint count = mod.TablesStream.TypeRefTable.Rows;
			for (uint rid = 1; rid <= count; rid++) {
				if (mod.ResolveTypeRef(rid) is TypeRef { HasCustomAttributes: true } typeRef)
					AddTypeRef(typeRef);
			}
			isAddingUnusedAttributes = false;
		}
		bool isAddingUnusedAttributes;
		bool hasUnusedAttributeError;

		/// <summary>
		/// The runtime finds the modules of a multi-module assembly with the manifest's <c>File</c> table. A module (a
		/// <see cref="ModuleDef"/>) has no list of its assembly's files, so these rows are written even if nothing else
		/// (an exported type, a resource) references them: the original file's rows of modules that weren't removed from
		/// <see cref="AssemblyDef.Modules"/> or merged into another module, the original rows with the name of a written <c>ModuleRef</c>, and a new row
		/// for each new <c>ModuleRef</c> that is the scope of a type or a member.
		/// </summary>
		void AddModuleRefFiles() {
			using var _ = errorContext.SetSource("files");
			var asm = module.Assembly;
			if (module is ModuleDefMD mod) {
				uint count = mod.TablesStream.FileTable.Rows;
				for (uint rid = 1; rid <= count; rid++) {
					var file = mod.ResolveFile(rid);
					if (file is null)
						continue;
					if (moduleRefNames.Contains(UTF8String.ToSystemStringOrEmpty(file.Name)) ||
						file.ContainsMetadata && asm is AssemblyDefMD asmMD && asmMD.HasModuleOfFile(mod, rid))
						AddFile(file);
				}
			}

			if (newScopeModuleRefs.Count == 0 || asm is null || asm.ManifestModule != module)
				return;
			var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { UTF8String.ToSystemStringOrEmpty(module.Name) };
			foreach (var file in fileDefInfos.Keys)
				names.Add(UTF8String.ToSystemStringOrEmpty(file.Name));
			// In the order of the ModuleRef table, so that the output is deterministic
			foreach (var modRef in moduleRefInfos.Keys) {
				// The hash isn't known. .NET Framework loads a module without a hash. There's no file without a name:
				// Assembly.GetTypes() would throw because of the row.
				if (newScopeModuleRefs.Contains(modRef) && !UTF8String.IsNullOrEmpty(modRef.Name) && names.Add(UTF8String.ToSystemStringOrEmpty(modRef.Name)))
					AddFile(new FileDefUser(modRef.Name, FileAttributes.ContainsMetadata, null));
			}
		}

		// System.Reflection.Metadata (with its default options) refuses to read a WinMD file ("WindowsRuntime" in the
		// version string) without an AssemblyRef named mscorlib, even if nothing references it (it's the template of
		// the assembly references of the projected types). Roslyn writes one that nothing references.
		void AddWinMDCorLibReference() {
			var version = options.MetadataHeaderOptions.VersionString;
			if (version is null || version.IndexOf("WindowsRuntime", StringComparison.Ordinal) < 0)
				return;
			foreach (var asmRef in assemblyRefInfos.Keys) {
				if (IsMscorlib(asmRef))
					return;
			}
			AssemblyRef? corlib = null;
			foreach (var asmRef in module.GetAssemblyRefs()) {
				if (IsMscorlib(asmRef)) {
					corlib = asmRef;
					break;
				}
			}
			if (corlib is null && module.CorLibTypes.AssemblyRef is { } corLibRef && IsMscorlib(corLibRef))
				corlib = corLibRef;
			if (corlib is null)
				return;
			using var _ = errorContext.SetSource("WinMD mscorlib reference");
			AddAssemblyRef(corlib);

			static bool IsMscorlib(AssemblyRef asmRef) => UTF8String.ToSystemStringOrEmpty(asmRef.Name) == "mscorlib";
		}

		/// <summary>
		/// Adds the entry point. It's only needed if it's a <see cref="FileDef"/> since if it's
		/// a <see cref="MethodDef"/>, it will have already been added.
		/// </summary>
		void InitializeEntryPoint() {
			using var _ = errorContext.SetSource("entry point");
			if (module.ManagedEntryPoint is FileDef epFile)
				AddFile(epFile);
		}

		/// <summary>
		/// Sorts all unsorted tables except <c>GenericParamConstraint</c> and <c>CustomAttribute</c>
		/// </summary>
		void SortTables() {
			classLayoutInfos.Sort((a, b) => a.row.Parent.CompareTo(b.row.Parent));
			hasConstantInfos.Sort((a, b) => a.row.Parent.CompareTo(b.row.Parent));
			declSecurityInfos.Sort((a, b) => a.row.Parent.CompareTo(b.row.Parent));
			fieldLayoutInfos.Sort((a, b) => a.row.Field.CompareTo(b.row.Field));
			fieldMarshalInfos.Sort((a, b) => a.row.Parent.CompareTo(b.row.Parent));
			fieldRVAInfos.Sort((a, b) => a.row.Field.CompareTo(b.row.Field));
			implMapInfos.Sort((a, b) => a.row.MemberForwarded.CompareTo(b.row.MemberForwarded));
			methodImplInfos.Sort((a, b) => a.row.Class.CompareTo(b.row.Class));
			methodSemanticsInfos.Sort((a, b) => a.row.Association.CompareTo(b.row.Association));
			nestedClassInfos.Sort((a, b) => a.row.NestedClass.CompareTo(b.row.NestedClass));
			genericParamInfos.Sort((a, b) => {
				if (a.row.Owner != b.row.Owner)
					return a.row.Owner.CompareTo(b.row.Owner);
				// Not Number: the number in a signature is the index of the row, so the rows of a file that was read like
				// Mono reads it must stay in the same order
				return a.data.SignatureNumber.CompareTo(b.data.SignatureNumber);
			});
			interfaceImplInfos.Sort((a, b) => a.row.Class.CompareTo(b.row.Class));

			tablesHeap.ClassLayoutTable.IsSorted = true;
			tablesHeap.ConstantTable.IsSorted = true;
			tablesHeap.DeclSecurityTable.IsSorted = true;
			tablesHeap.FieldLayoutTable.IsSorted = true;
			tablesHeap.FieldMarshalTable.IsSorted = true;
			tablesHeap.FieldRVATable.IsSorted = true;
			tablesHeap.GenericParamTable.IsSorted = true;
			tablesHeap.ImplMapTable.IsSorted = true;
			tablesHeap.InterfaceImplTable.IsSorted = true;
			tablesHeap.MethodImplTable.IsSorted = true;
			tablesHeap.MethodSemanticsTable.IsSorted = true;
			tablesHeap.NestedClassTable.IsSorted = true;

			// These two are also sorted
			tablesHeap.EventMapTable.IsSorted = true;
			tablesHeap.PropertyMapTable.IsSorted = true;

			foreach (var info in classLayoutInfos.infos) tablesHeap.ClassLayoutTable.Create(info.row);
			foreach (var info in hasConstantInfos.infos) tablesHeap.ConstantTable.Create(info.row);
			foreach (var info in declSecurityInfos.infos) tablesHeap.DeclSecurityTable.Create(info.row);
			foreach (var info in fieldLayoutInfos.infos) tablesHeap.FieldLayoutTable.Create(info.row);
			foreach (var info in fieldMarshalInfos.infos) tablesHeap.FieldMarshalTable.Create(info.row);
			foreach (var info in fieldRVAInfos.infos) tablesHeap.FieldRVATable.Create(info.row);
			foreach (var info in genericParamInfos.infos) tablesHeap.GenericParamTable.Create(info.row);
			foreach (var info in implMapInfos.infos) tablesHeap.ImplMapTable.Create(info.row);
			foreach (var info in interfaceImplInfos.infos) tablesHeap.InterfaceImplTable.Create(info.row);
			foreach (var info in methodImplInfos.infos) tablesHeap.MethodImplTable.Create(info.row);
			foreach (var info in methodSemanticsInfos.infos) tablesHeap.MethodSemanticsTable.Create(info.row);
			foreach (var info in nestedClassInfos.infos) tablesHeap.NestedClassTable.Create(info.row);

			// The rid is the index of the sorted row + 1 and not the rid of info.data: the same instance can be in
			// two rows (eg. an InterfaceImpl that is in the Interfaces list of two types)
			for (int i = 0; i < interfaceImplInfos.infos.Count; i++) {
				var info = interfaceImplInfos.infos[i];
				if (info.data.HasCustomAttributes || (HasDebugMetadata && info.data.HasCustomDebugInfos)) {
					uint rid = (uint)i + 1;
					AddCustomAttributes(Table.InterfaceImpl, rid, info.data);
					AddCustomDebugInformationList(Table.InterfaceImpl, rid, info.data);
				}
			}
			for (int i = 0; i < declSecurityInfos.infos.Count; i++) {
				var info = declSecurityInfos.infos[i];
				if (info.data.HasCustomAttributes || (HasDebugMetadata && info.data.HasCustomDebugInfos)) {
					uint rid = (uint)i + 1;
					AddCustomAttributes(Table.DeclSecurity, rid, info.data);
					AddCustomDebugInformationList(Table.DeclSecurity, rid, info.data);
				}
			}
			for (int i = 0; i < genericParamInfos.infos.Count; i++) {
				var info = genericParamInfos.infos[i];
				if (info.data.HasCustomAttributes || (HasDebugMetadata && info.data.HasCustomDebugInfos)) {
					uint rid = (uint)i + 1;
					AddCustomAttributes(Table.GenericParam, rid, info.data);
					AddCustomDebugInformationList(Table.GenericParam, rid, info.data);
				}
			}
		}

		/// <summary>
		/// Initializes the <c>GenericParamConstraint</c> table
		/// </summary>
		void InitializeGenericParamConstraintTable() {
			foreach (var type in allTypeDefs) {
				if (type is null)
					continue;
				using var _ = errorContext.SetSource(type);
				if (type.HasGenericParameters)
					AddGenericParamConstraints(type.GenericParameters);
				var methods = type.Methods;
				int count = methods.Count;
				for (int i = 0; i < count; i++) {
					var method = methods[i];
					if (method is null)
						continue;
					using var __ = errorContext.SetSource(method);
					if (method.HasGenericParameters)
						AddGenericParamConstraints(method.GenericParameters);
				}
			}
			genericParamConstraintInfos.Sort((a, b) => a.row.Owner.CompareTo(b.row.Owner));
			tablesHeap.GenericParamConstraintTable.IsSorted = true;
			foreach (var info in genericParamConstraintInfos.infos)
				tablesHeap.GenericParamConstraintTable.Create(info.row);
			for (int i = 0; i < genericParamConstraintInfos.infos.Count; i++) {
				var info = genericParamConstraintInfos.infos[i];
				if (info.data.HasCustomAttributes || (HasDebugMetadata && info.data.HasCustomDebugInfos)) {
					uint rid = (uint)i + 1;
					AddCustomAttributes(Table.GenericParamConstraint, rid, info.data);
					AddCustomDebugInformationList(Table.GenericParamConstraint, rid, info.data);
				}
			}
		}

		/// <summary>
		/// Inserts all custom attribute / custom debug info rows in the tables and sort them
		/// </summary>
		void InitializeCustomAttributeAndCustomDebugInfoTables() {
			customAttributeInfos.Sort((a, b) => a.row.Parent.CompareTo(b.row.Parent));
			tablesHeap.CustomAttributeTable.IsSorted = true;
			foreach (var info in customAttributeInfos.infos)
				tablesHeap.CustomAttributeTable.Create(info.row);

			if (debugMetadata is not null) {
				debugMetadata.stateMachineMethodInfos.Sort((a, b) => a.row.MoveNextMethod.CompareTo(b.row.MoveNextMethod));
				debugMetadata.tablesHeap.StateMachineMethodTable.IsSorted = true;
				foreach (var info in debugMetadata.stateMachineMethodInfos.infos)
					debugMetadata.tablesHeap.StateMachineMethodTable.Create(info.row);

				debugMetadata.customDebugInfos.Sort((a, b) => a.row.Parent.CompareTo(b.row.Parent));
				debugMetadata.tablesHeap.CustomDebugInformationTable.IsSorted = true;
				foreach (var info in debugMetadata.customDebugInfos.infos)
					debugMetadata.tablesHeap.CustomDebugInformationTable.Create(info.row);
			}
		}

		struct MethodScopeDebugInfo {
			public MethodDef Method;
			public uint MethodRid;
			public PdbScope Scope;
			public PdbImportScope? ImportScope;
			public uint ScopeStart;
			public uint ScopeLength;
			public int Index;
		}

		/// <summary>
		/// Writes all method bodies
		/// </summary>
		void WriteMethodBodies() {
			Debug2.Assert(!isStandaloneDebugMetadata);
			if (NoMethodBodies)
				return;
			int numMethods = NumberOfMethods;
			int methodNum = 0;
			int notifyNum = 0;
			// Writing method bodies is the most expensive part and takes the longest
			const int numNotifyEvents = 40;
			int notifyAfter = numMethods / numNotifyEvents;

			var debugMetadata = this.debugMetadata;
			var methodBodies = this.methodBodies;
			var methodToBody = this.methodToBody;

			List<MethodScopeDebugInfo>? methodScopeDebugInfos;
			List<PdbScope>? scopeStack;
			List<uint>? scopeParentRanges;
			List<PdbImportScope?>? scopeParentImports;
			HashSet<PdbScope>? visitedScopes;
			SerializerMethodContext? serializerMethodContext;
			if (debugMetadata is null) {
				methodScopeDebugInfos = null;
				scopeStack = null;
				scopeParentRanges = null;
				scopeParentImports = null;
				visitedScopes = null;
				serializerMethodContext = null;
			}
			else {
				methodScopeDebugInfos = [];
				scopeStack = [];
				scopeParentRanges = [];
				scopeParentImports = [];
				visitedScopes = [];
				serializerMethodContext = AllocSerializerMethodContext();
			}

			bool keepMaxStack = KeepOldMaxStack;
			var writer = new MethodBodyWriter(this);
			foreach (var type in allTypeDefs) {
				if (type is null)
					continue;

				using var _ = errorContext.SetSource(type);

				var methods = type.Methods;
				for (int i = 0; i < methods.Count; i++) {
					var method = methods[i];
					if (method is null)
						continue;

					using var __ = errorContext.SetSource(method);

					if (methodNum++ == notifyAfter && notifyNum < numNotifyEvents) {
						RaiseProgress(Writer.MetadataEvent.BeginWriteMethodBodies, (double)methodNum / numMethods);
						notifyNum++;
						notifyAfter = (int)((double)numMethods / numNotifyEvents * (notifyNum + 1));
					}

					uint localVarSigTok = 0;

					var cilBody = method.Body;
					if (cilBody is not null) {
						writer.Reset(cilBody, keepMaxStack || cilBody.KeepOldMaxStack);
						writer.IgnoreOrigLocalVarSigTok = cilBody.MetadataBodyModule is { } bodyModule && bodyModule != module;
						writer.Write();
						var origRva = method.RVA;
						// The old location can only be reused if this body was there. The body or the method could be from another
						// method or module, there's then other data at the RVA.
						uint origSize = cilBody.MetadataBodyModule == module && cilBody.MetadataBodyRva == origRva ? cilBody.MetadataBodySize : 0;
						var mb = methodBodies.Add(new MethodBody(writer.Code, writer.ExtraSections, writer.LocalVarSigTok), origRva, origSize);
						methodToBody[method] = mb;
						localVarSigTok = writer.LocalVarSigTok;
					}
					else {
						var nativeBody = method.NativeBody;
						if (nativeBody is not null) {
							if (method is MethodDefMD methodMD && methodMD.ReaderModule != module && IsOriginalNativeBody(method, nativeBody))
								Warning("Method '{0}' (0x{1:X8}) has a native body that's in the file of another module, its RVA is wrong in this file", method, method.MDToken.Raw);
							methodToNativeBody[method] = nativeBody;
						}
						else if (method.MethodBody is not null)
							Error("Unsupported method body");
					}

					if (debugMetadata is not null) {
						uint rid = GetRid(method);

						if (cilBody is not null) {
							var rootScope = cilBody.PdbMethod?.Scope;
							if (rootScope is not null) {
								// We don't need to write empty scopes
								if (IsEmptyRootScope(cilBody, rootScope)) {
									// All child scopes are null
									if (rootScope.Scopes.Count != 0)
										Error("PDB scope is null");
								}
								else {
									serializerMethodContext!.SetBody(method);
									// A scope can be reached twice only if the user's Scopes lists
									// have a loop or share a scope. Write it once so a loop ends.
									visitedScopes!.Clear();
									scopeStack!.Add(rootScope);
									// The start and end offsets of the parent of every scope in scopeStack
									scopeParentRanges!.Clear();
									scopeParentRanges.Add(0);
									scopeParentRanges.Add(uint.MaxValue);
									// The import scope of the parent of every scope in scopeStack
									scopeParentImports!.Clear();
									scopeParentImports.Add(null);
									while (scopeStack.Count > 0) {
										var scope = scopeStack[scopeStack.Count - 1];
										scopeStack.RemoveAt(scopeStack.Count - 1);
										uint parentEnd = scopeParentRanges[scopeParentRanges.Count - 1];
										uint parentStart = scopeParentRanges[scopeParentRanges.Count - 2];
										scopeParentRanges.RemoveRange(scopeParentRanges.Count - 2, 2);
										// A debugger only uses the import scope of the innermost scope. If it has none, there
										// are no imports at all, eg. in a new scope that the user added.
										var importScope = scope?.ImportScope ?? scopeParentImports[scopeParentImports.Count - 1];
										scopeParentImports.RemoveAt(scopeParentImports.Count - 1);
										if (scope is null) {
											Error("PDB scope is null");
											continue;
										}
										if (!visitedScopes.Add(scope)) {
											Error("PDB scope is used more than once in the method (Scopes loop?)");
											continue;
										}
										uint scopeStart, scopeEnd;
										if (scope == rootScope) {
											// The first scope of a method must span all of its instructions
											scopeStart = 0;
											scopeEnd = serializerMethodContext.GetOffset(null);
										}
										else {
											// null is the end of the method
											if (scope.IsLostWithoutStart)
												Warning("PdbScope.Start is null: it's an empty scope at the end of the method and it isn't written");
											scopeStart = serializerMethodContext.GetOffset(scope.Start);
											scopeEnd = serializerMethodContext.GetOffset(scope.End);
											if (scopeEnd < scopeStart) {
												Error("PDB scope's end instruction is before its start instruction");
												scopeEnd = scopeStart;
											}
											if (scopeStart < parentStart || scopeEnd > parentEnd) {
												// The file has no tree, only the ranges. A reader builds the tree from them:
												// this scope would be the parent of its parent, or a child of another scope.
												// Its range is still written (made shorter below if it overlaps another one).
												Error("PDB scope isn't inside its parent scope");
											}
										}
										// Pre-order, child scopes in list order: see the sort below
										var childScopes = scope.Scopes;
										for (int j = childScopes.Count - 1; j >= 0; j--) {
											scopeStack.Add(childScopes[j]);
											scopeParentRanges.Add(scopeStart);
											scopeParentRanges.Add(scopeEnd);
											scopeParentImports.Add(importScope);
										}
										// The length of a scope can't be 0. A scope without instructions isn't written,
										// its locals couldn't be seen at any instruction.
										if (scopeEnd == scopeStart)
											continue;
										methodScopeDebugInfos!.Add(new MethodScopeDebugInfo() {
											Method = method,
											MethodRid = rid,
											Scope = scope,
											ImportScope = importScope,
											ScopeStart = scopeStart,
											ScopeLength = scopeEnd - scopeStart,
											Index = methodScopeDebugInfos.Count,
										});
									}
								}
							}
						}

						// Always add CDIs even if it has no managed method body
						AddCustomDebugInformationList(method, rid, localVarSigTok);
					}
				}
			}
			if (debugMetadata is not null) {
				methodScopeDebugInfos!.Sort((a, b) => {
					int c = a.MethodRid.CompareTo(b.MethodRid);
					if (c != 0)
						return c;
					c = a.ScopeStart.CompareTo(b.ScopeStart);
					if (c != 0)
						return c;
					c = b.ScopeLength.CompareTo(a.ScopeLength);
					if (c != 0)
						return c;
					// List<T>.Sort() isn't a stable sort. A reader makes a scope a child of the previous scope if
					// they have the same range, so a scope must be written before its child scopes, and scopes
					// with the same parent in the same order as in the list.
					return a.Index.CompareTo(b.Index);
				});
				MethodDef? currentMethod = null;
				MetadataErrorContext.ErrorSource currentSource = default;
				// The ends of the scopes that the current scope is inside of
				var scopeEnds = new List<uint>();
				foreach (var info in methodScopeDebugInfos) {
					if (info.Method != currentMethod) {
						currentSource.Dispose();
						currentMethod = info.Method;
						currentSource = errorContext.SetSource(currentMethod);
						scopeEnds.Clear();
					}
					// Two scopes of a method must not overlap, unless one of them is inside the other one. The
					// scopes are sorted, so a scope that starts inside the previous scopes must also end there.
					// The sorted order is still correct if the scope is made shorter.
					uint scopeEnd = info.ScopeStart + info.ScopeLength;
					while (scopeEnds.Count > 0 && scopeEnds[scopeEnds.Count - 1] <= info.ScopeStart)
						scopeEnds.RemoveAt(scopeEnds.Count - 1);
					if (scopeEnds.Count > 0 && scopeEnd > scopeEnds[scopeEnds.Count - 1]) {
						Error("PDB scope overlaps another scope but isn't inside of it, writing a shorter scope");
						scopeEnd = scopeEnds[scopeEnds.Count - 1];
					}
					scopeEnds.Add(scopeEnd);
					uint localScopeRid = (uint)debugMetadata.localScopeInfos.infos.Count + 1;
					var row = new RawLocalScopeRow(info.MethodRid, AddImportScope(info.ImportScope),
						(uint)debugMetadata.tablesHeap.LocalVariableTable.Rows + 1,
						(uint)debugMetadata.tablesHeap.LocalConstantTable.Rows + 1,
						info.ScopeStart, scopeEnd - info.ScopeStart);
					debugMetadata.localScopeInfos.Add(info.Scope, row);
					var variables = info.Scope.Variables;
					int count = variables.Count;
					for (int i = 0; i < count; i++) {
						var local = variables[i];
						AddLocalVariable(local, currentMethod.Body);
					}
					var constants = info.Scope.Constants;
					count = constants.Count;
					for (int i = 0; i < count; i++) {
						var constant = constants[i];
						AddLocalConstant(constant);
					}
					AddCustomDebugInformationList(Table.LocalScope, localScopeRid, info.Scope.CustomDebugInfos);
				}
				currentSource.Dispose();

				debugMetadata.tablesHeap.LocalScopeTable.IsSorted = true;
				foreach (var info in debugMetadata.localScopeInfos.infos)
					debugMetadata.tablesHeap.LocalScopeTable.Create(info.row);
			}
			if (serializerMethodContext is not null)
				Free(ref serializerMethodContext);
		}

		static bool IsEmptyRootScope(CilBody cilBody, PdbScope scope) {
			if (scope.Variables.Count != 0)
				return false;
			if (scope.Constants.Count != 0)
				return false;
			if (scope.Namespaces.Count != 0)
				return false;
			if (scope.ImportScope is not null)
				return false;
			var scopes = scope.Scopes;
			int count = scopes.Count;
			for (int i = 0; i < count; i++) {
				// null scopes are reported by the caller
				if (scopes[i] is not null)
					return false;
			}
			if (scope.CustomDebugInfos.Count != 0)
				return false;
			if (scope.End is not null)
				return false;
			if (cilBody.Instructions.Count != 0 && cilBody.Instructions[0] != scope.Start)
				return false;

			return true;
		}

		/// <summary>
		/// Checks whether a list is empty or whether it contains only <c>null</c>s
		/// </summary>
		/// <typeparam name="T">Any type</typeparam>
		/// <param name="list">The list</param>
		/// <returns><c>true</c> if the list is empty or if it contains only <c>null</c>s, <c>false</c> otherwise</returns>
		protected static bool IsEmpty<T>(IList<T> list) where T : class {
			if (list is null)
				return true;
			int count = list.Count;
			for (int i = 0; i < count; i++) {
				if (list[i] is not null)
					return false;
			}
			return true;
		}

		/// <inheritdoc/>
		public MDToken GetToken(object? o) {
			if (o is TypeSig) {
				Error("Instruction operand is a TypeSig, it must be an ITypeDefOrRef. Use ToTypeDefOrRef()");
				return new MDToken((Table)0xFF, 0x00FFFFFF);
			}

			if (o is IMDTokenProvider tp)
				return new MDToken(tp.MDToken.Table, AddMDTokenProvider(tp));

			if (o is string s)
				return new MDToken((Table)0x70, usHeap.Add(s));

			if (o is MethodSig methodSig)
				return new MDToken(Table.StandAloneSig, AddStandAloneSig(methodSig, methodSig.OriginalToken));

			if (o is FieldSig fieldSig)
				return new MDToken(Table.StandAloneSig, AddStandAloneSig(fieldSig, 0));

			if (o is null)
				Error("Instruction operand is null");
			else
				Error("Invalid instruction operand");
			return new MDToken((Table)0xFF, 0x00FFFFFF);
		}

		/// <inheritdoc/>
		public virtual MDToken GetToken(IList<TypeSig>? locals, uint origToken) {
			if (locals is null || locals.Count == 0)
				return new MDToken((Table)0, 0);

			var row = new RawStandAloneSigRow(GetSignature(new LocalSig(locals, false)));
			uint rid = tablesHeap.StandAloneSigTable.Add(row);
			//TODO: Add custom attributes
			//TODO: Add custom debug infos
			return new MDToken(Table.StandAloneSig, rid);
		}

		/// <summary>
		/// Adds a <see cref="StandAloneSig"/>
		/// </summary>
		/// <param name="methodSig">Method signature</param>
		/// <param name="origToken">Original <c>StandAloneSig</c> token or 0 if none</param>
		/// <returns>Its new rid</returns>
		protected virtual uint AddStandAloneSig(MethodSig? methodSig, uint origToken) {
			if (methodSig is null) {
				Error("StandAloneSig: MethodSig is null");
				return 0;
			}

			var row = new RawStandAloneSigRow(GetSignature(methodSig));
			uint rid = tablesHeap.StandAloneSigTable.Add(row);
			//TODO: Add custom attributes
			//TODO: Add custom debug infos
			return rid;
		}

		/// <summary>
		/// Adds a <see cref="StandAloneSig"/>
		/// </summary>
		/// <param name="fieldSig">FIeld signature</param>
		/// <param name="origToken">Original <c>StandAloneSig</c> token or 0 if none</param>
		/// <returns>Its new rid</returns>
		protected virtual uint AddStandAloneSig(FieldSig? fieldSig, uint origToken) {
			if (fieldSig is null) {
				Error("StandAloneSig: FieldSig is null");
				return 0;
			}

			var row = new RawStandAloneSigRow(GetSignature(fieldSig));
			uint rid = tablesHeap.StandAloneSigTable.Add(row);
			//TODO: Add custom attributes
			//TODO: Add custom debug infos
			return rid;
		}

		uint AddMDTokenProvider(IMDTokenProvider tp) {
			if (tp is IInvalidMetadataObject invalidObject) {
				// An object that couldn't be read (invalid metadata) or null that the user passed in
				Error("{0} is invalid", invalidObject.InvalidObjectKind);
				return 0;
			}
			if (tp is not null) {
				switch (tp.MDToken.Table) {
				case Table.Module:
					return AddModule((ModuleDef)tp);

				case Table.TypeRef:
					return AddTypeRef((TypeRef)tp);

				case Table.TypeDef:
					return GetRid((TypeDef)tp);

				case Table.Field:
					return GetRid((FieldDef)tp);

				case Table.Method:
					return GetRid((MethodDef)tp);

				case Table.Param:
					return GetRid((ParamDef)tp);

				case Table.MemberRef:
					return AddMemberRef((MemberRef)tp);

				case Table.StandAloneSig:
					return AddStandAloneSig((StandAloneSig)tp);

				case Table.Event:
					return GetRid((EventDef)tp);

				case Table.Property:
					return GetRid((PropertyDef)tp);

				case Table.ModuleRef:
					// The scope of a type or a member, not the native DLL of a P/Invoke method
					if (tp is not IMDTokenProviderMD)
						newScopeModuleRefs.Add((ModuleRef)tp);
					return AddModuleRef((ModuleRef)tp);

				case Table.TypeSpec:
					return AddTypeSpec((TypeSpec)tp);

				case Table.Assembly:
					return AddAssembly((AssemblyDef)tp, null);

				case Table.AssemblyRef:
					return AddAssemblyRef((AssemblyRef)tp);

				case Table.File:
					return AddFile((FileDef)tp);

				case Table.ExportedType:
					return AddExportedType((ExportedType)tp);

				case Table.MethodSpec:
					return AddMethodSpec((MethodSpec)tp);

				case Table.FieldPtr:
				case Table.MethodPtr:
				case Table.ParamPtr:
				case Table.InterfaceImpl:
				case Table.Constant:
				case Table.CustomAttribute:
				case Table.FieldMarshal:
				case Table.DeclSecurity:
				case Table.ClassLayout:
				case Table.FieldLayout:
				case Table.EventMap:
				case Table.EventPtr:
				case Table.PropertyMap:
				case Table.PropertyPtr:
				case Table.MethodSemantics:
				case Table.MethodImpl:
				case Table.ImplMap:
				case Table.FieldRVA:
				case Table.ENCLog:
				case Table.ENCMap:
				case Table.AssemblyProcessor:
				case Table.AssemblyOS:
				case Table.AssemblyRefProcessor:
				case Table.AssemblyRefOS:
				case Table.ManifestResource:
				case Table.NestedClass:
				case Table.GenericParam:
				case Table.GenericParamConstraint:
				case Table.Document:
				case Table.MethodDebugInformation:
				case Table.LocalScope:
				case Table.LocalVariable:
				case Table.LocalConstant:
				case Table.ImportScope:
				case Table.StateMachineMethod:
				case Table.CustomDebugInformation:
				default:
					break;
				}
			}

			if (tp is null)
				Error("IMDTokenProvider is null");
			else
				Error("Invalid IMDTokenProvider");
			return 0;
		}

		/// <summary>
		/// Adds a <see cref="ITypeDefOrRef"/>
		/// </summary>
		/// <param name="tdr">Value</param>
		/// <returns>Its encoded token</returns>
		protected uint AddTypeDefOrRef(ITypeDefOrRef? tdr) {
			if (tdr is null) {
				Error("TypeDefOrRef is null");
				return 0;
			}
			if (tdr.IsInvalid()) {
				// It couldn't be read (invalid metadata) or the user passed in null
				Error("TypeDefOrRef is invalid");
				return 0;
			}

			var token = new MDToken(tdr.MDToken.Table, AddMDTokenProvider(tdr));
			if (!CodedToken.TypeDefOrRef.Encode(token, out uint encodedToken)) {
				Error("Can't encode TypeDefOrRef token 0x{0:X8}.", token.Raw);
				encodedToken = 0;
			}
			return encodedToken;
		}

		/// <summary>
		/// The <c>ResolutionScope</c> column of a <see cref="TypeRef"/> whose <c>ResolutionScope</c> closes an
		/// infinite loop: a <c>TypeRef</c> coded token with rid 0
		/// </summary>
		internal const uint InvalidTypeRefResolutionScope = 3;

		/// <summary>
		/// Gets the <see cref="TypeRef"/>s in the <c>ResolutionScope</c> chain of <paramref name="tr"/> that
		/// haven't been added yet, innermost first. Nothing is added to <paramref name="typeRefInfos"/>.
		/// </summary>
		/// <param name="tr">The type ref</param>
		/// <param name="typeRefInfos">All added type refs</param>
		/// <param name="isLoop"><c>true</c> if the chain is an infinite loop. The last returned type ref (or
		/// <paramref name="tr"/> if nothing is returned) is the one whose <c>ResolutionScope</c> closes the loop.</param>
		/// <returns></returns>
		internal static List<TypeRef>? GetTypeRefScopesToAdd(TypeRef tr, Rows<TypeRef> typeRefInfos, out bool isLoop) {
			isLoop = false;
			List<TypeRef>? scopes = null;
			HashSet<TypeRef>? seen = null;
			var scope = tr.ResolutionScope as TypeRef;
			while (scope is not null && !typeRefInfos.Exists(scope)) {
				if (scope == tr) {
					isLoop = true;
					break;
				}
				scopes ??= [];
				const int maxListSearch = 8;
				if (scopes.Count < maxListSearch) {
					if (scopes.Contains(scope)) {
						isLoop = true;
						break;
					}
				}
				else {
					seen ??= [.. scopes];
					if (!seen.Add(scope)) {
						isLoop = true;
						break;
					}
				}
				scopes.Add(scope);
				scope = scope.ResolutionScope as TypeRef;
			}
			return scopes;
		}

		/// <summary>
		/// Adds a <see cref="IResolutionScope"/>
		/// </summary>
		/// <param name="rs">Value</param>
		/// <returns>Its encoded token</returns>
		protected uint AddResolutionScope(IResolutionScope? rs) {
			// The current assembly isn't a real assembly: no scope means the same thing
			if (rs is null || rs == AssemblyRef.CurrentAssembly) {
				return 0;
			}

			var token = new MDToken(rs.MDToken.Table, AddMDTokenProvider(rs));
			if (!CodedToken.ResolutionScope.Encode(token, out uint encodedToken)) {
				Error("Can't encode ResolutionScope token 0x{0:X8}.", token.Raw);
				encodedToken = 0;
			}
			return encodedToken;
		}

		/// <summary>
		/// Adds a <see cref="IMethodDefOrRef"/>
		/// </summary>
		/// <param name="mdr">Value</param>
		/// <returns>Its encoded token</returns>
		protected uint AddMethodDefOrRef(IMethodDefOrRef? mdr) {
			if (mdr is null) {
				Error("MethodDefOrRef is null");
				return 0;
			}
			if (mdr is IInvalidMetadataObject) {
				// It couldn't be read (invalid metadata) or the user passed in null
				Error("MethodDefOrRef is invalid");
				return 0;
			}

			var token = new MDToken(mdr.MDToken.Table, AddMDTokenProvider(mdr));
			if (!CodedToken.MethodDefOrRef.Encode(token, out uint encodedToken)) {
				Error("Can't encode MethodDefOrRef token 0x{0:X8}.", token.Raw);
				encodedToken = 0;
			}
			return encodedToken;
		}

		/// <summary>
		/// Adds a <see cref="IMemberRefParent"/>
		/// </summary>
		/// <param name="parent">Value</param>
		/// <returns>Its encoded token</returns>
		protected uint AddMemberRefParent(IMemberRefParent? parent) {
			if (parent is null) {
				Error("MemberRefParent is null");
				return 0;
			}
			if (parent is IInvalidMetadataObject) {
				// It couldn't be read (invalid metadata) or the user passed in null
				Error("MemberRefParent is invalid");
				return 0;
			}

			var token = new MDToken(parent.MDToken.Table, AddMDTokenProvider(parent));
			if (!CodedToken.MemberRefParent.Encode(token, out uint encodedToken)) {
				Error("Can't encode MemberRefParent token 0x{0:X8}.", token.Raw);
				encodedToken = 0;
			}
			return encodedToken;
		}

		/// <summary>
		/// Adds a <see cref="IImplementation"/>
		/// </summary>
		/// <param name="impl">Value</param>
		/// <returns>Its encoded token</returns>
		protected uint AddImplementation(IImplementation? impl) {
			if (impl is null) {
				Error("Implementation is null");
				return 0;
			}
			if (impl is IInvalidMetadataObject) {
				// It couldn't be read (invalid metadata) or the user passed in null
				Error("Implementation is invalid");
				return 0;
			}

			var token = new MDToken(impl.MDToken.Table, AddMDTokenProvider(impl));
			if (!CodedToken.Implementation.Encode(token, out uint encodedToken)) {
				Error("Can't encode Implementation token 0x{0:X8}.", token.Raw);
				encodedToken = 0;
			}
			return encodedToken;
		}

		/// <summary>
		/// Adds a <see cref="ICustomAttributeType"/>
		/// </summary>
		/// <param name="cat">Value</param>
		/// <returns>Its encoded token</returns>
		protected uint AddCustomAttributeType(ICustomAttributeType? cat) {
			if (cat is null) {
				Error("CustomAttributeType is null");
				return 0;
			}
			if (cat is IInvalidMetadataObject) {
				// It couldn't be read (invalid metadata) or the user passed in null
				Error("CustomAttributeType is invalid");
				return 0;
			}

			var token = new MDToken(cat.MDToken.Table, AddMDTokenProvider(cat));
			if (!CodedToken.CustomAttributeType.Encode(token, out uint encodedToken)) {
				Error("Can't encode CustomAttributeType token 0x{0:X8}.", token.Raw);
				encodedToken = 0;
			}
			return encodedToken;
		}

		/// <summary>
		/// Adds a <c>NestedType</c> row
		/// </summary>
		/// <param name="nestedType">Nested type</param>
		/// <param name="declaringType">Declaring type</param>
		protected void AddNestedType(TypeDef? nestedType, TypeDef? declaringType) {
			if (nestedType is null || declaringType is null)
				return;
			uint nestedRid = GetRid(nestedType);
			uint dtRid = GetRid(declaringType);
			if (nestedRid == 0 || dtRid == 0)
				return;
			var row = new RawNestedClassRow(nestedRid, dtRid);
			nestedClassInfos.Add(nestedType, row);
		}

		/// <summary>
		/// Adds a <c>Module</c> row
		/// </summary>
		/// <param name="module">Module</param>
		/// <returns>Its new rid</returns>
		protected uint AddModule(ModuleDef? module) {
			if (module is null) {
				Error("Module is null");
				return 0;
			}
			if (this.module != module) {
				Error("Module '{0}' must be referenced with a ModuleRef, not a ModuleDef.", module);
				// A file only has one row: this module's. It's also the module that the runtime uses if a TypeRef's scope is a Module row.
				return 1;
			}
			if (moduleDefInfos.TryGetRid(module, out uint rid))
				return rid;
			var row = new RawModuleRow(module.Generation,
								stringsHeap.Add(module.Name),
								guidHeap.Add(module.Mvid),
								guidHeap.Add(module.EncId),
								guidHeap.Add(module.EncBaseId));
			rid = tablesHeap.ModuleTable.Add(row);
			moduleDefInfos.Add(module, rid);
			AddCustomAttributes(Table.Module, rid, module);
			AddCustomDebugInformationList(Table.Module, rid, module);
			return rid;
		}

		/// <summary>
		/// Adds a <c>ModuleRef</c> row
		/// </summary>
		/// <param name="modRef">Module ref</param>
		/// <returns>Its new rid</returns>
		protected uint AddModuleRef(ModuleRef? modRef) {
			if (modRef is null) {
				Error("ModuleRef is null");
				return 0;
			}
			if (moduleRefInfos.TryGetRid(modRef, out uint rid))
				return rid;
			var row = new RawModuleRefRow(stringsHeap.Add(modRef.Name));
			rid = tablesHeap.ModuleRefTable.Add(row);
			moduleRefInfos.Add(modRef, rid);
			moduleRefNames.Add(UTF8String.ToSystemStringOrEmpty(modRef.Name));
			AddCustomAttributes(Table.ModuleRef, rid, modRef);
			AddCustomDebugInformationList(Table.ModuleRef, rid, modRef);
			return rid;
		}

		/// <summary>
		/// Adds an <c>AssemblyRef</c> row
		/// </summary>
		/// <param name="asmRef">Assembly ref</param>
		/// <returns>Its new rid</returns>
		protected uint AddAssemblyRef(AssemblyRef? asmRef) {
			if (asmRef is null) {
				Error("AssemblyRef is null");
				return 0;
			}
			if (assemblyRefInfos.TryGetRid(asmRef, out uint rid))
				return rid;
			var version = Utils.CreateVersionWithNoUndefinedValues(asmRef.Version);
			if (!IsValidVersion(version))
				Error("AssemblyRef '{0}' has a version number that is bigger than 65535: {1}.", asmRef.Name, version);
			var row = new RawAssemblyRefRow(unchecked((ushort)version.Major),
							unchecked((ushort)version.Minor),
							unchecked((ushort)version.Build),
							unchecked((ushort)version.Revision),
							(uint)GetAssemblyRefAttributes(asmRef),
							blobHeap.Add(PublicKeyBase.GetRawData(asmRef.PublicKeyOrToken)),
							stringsHeap.Add(asmRef.Name),
							stringsHeap.Add(asmRef.Culture),
							blobHeap.Add(asmRef.Hash));
			rid = tablesHeap.AssemblyRefTable.Add(row);
			assemblyRefInfos.Add(asmRef, rid);
			AddCustomAttributes(Table.AssemblyRef, rid, asmRef);
			AddCustomDebugInformationList(Table.AssemblyRef, rid, asmRef);
			return rid;
		}

		// The flag says whether it's a public key or a token. It's not updated when PublicKeyOrToken is set.
		static AssemblyAttributes GetAssemblyRefAttributes(AssemblyRef asmRef) {
			var key = asmRef.PublicKeyOrToken;
			if (key.IsNullOrEmpty)
				return asmRef.Attributes;
			return key is PublicKey ? asmRef.Attributes | AssemblyAttributes.PublicKey : asmRef.Attributes & ~AssemblyAttributes.PublicKey;
		}

		// Each number of a version is 16 bits in the metadata. A bigger number is written with its low 16 bits
		// after the error, like System.Reflection.Metadata (which doesn't check it).
		static bool IsValidVersion(Version version) =>
			version.Major <= ushort.MaxValue && version.Minor <= ushort.MaxValue &&
			version.Build <= ushort.MaxValue && version.Revision <= ushort.MaxValue;

		/// <summary>
		/// Adds an <c>Assembly</c> row
		/// </summary>
		/// <param name="asm">Assembly</param>
		/// <param name="publicKey">The public key that should be used</param>
		/// <returns>Its new rid</returns>
		protected uint AddAssembly(AssemblyDef? asm, byte[]? publicKey) {
			if (asm is null) {
				Error("Assembly is null");
				return 0;
			}
			if (assemblyInfos.TryGetRid(asm, out uint rid))
				return rid;

			var asmAttrs = asm.Attributes;
			if (publicKey is not null)
				asmAttrs |= AssemblyAttributes.PublicKey;
			else
				publicKey = PublicKeyBase.GetRawData(asm.PublicKeyOrToken);

			var version = Utils.CreateVersionWithNoUndefinedValues(asm.Version);
			if (!IsValidVersion(version))
				Error("Assembly '{0}' has a version number that is bigger than 65535: {1}.", asm.Name, version);
			var row = new RawAssemblyRow((uint)asm.HashAlgorithm,
							unchecked((ushort)version.Major),
							unchecked((ushort)version.Minor),
							unchecked((ushort)version.Build),
							unchecked((ushort)version.Revision),
							(uint)asmAttrs,
							blobHeap.Add(publicKey),
							stringsHeap.Add(asm.Name),
							stringsHeap.Add(asm.Culture));
			rid = tablesHeap.AssemblyTable.Add(row);
			assemblyInfos.Add(asm, rid);
			AddDeclSecurities(new MDToken(Table.Assembly, rid), asm.DeclSecurities);
			AddCustomAttributes(Table.Assembly, rid, asm);
			AddCustomDebugInformationList(Table.Assembly, rid, asm);
			return rid;
		}

		/// <summary>
		/// Adds generic parameters
		/// </summary>
		/// <param name="token">New token of owner</param>
		/// <param name="gps">All generic params</param>
		protected void AddGenericParams(MDToken token, IList<GenericParam>? gps) {
			if (gps is null)
				return;
			int count = gps.Count;
			for (int i = 0; i < count; i++)
				AddGenericParam(token, gps[i]);
		}

		/// <summary>
		/// Adds a generic param
		/// </summary>
		/// <param name="owner">New token of owner</param>
		/// <param name="gp">Generic paramater</param>
		protected void AddGenericParam(MDToken owner, GenericParam? gp) {
			if (gp is null) {
				Error("GenericParam is null");
				return;
			}
			if (!CodedToken.TypeOrMethodDef.Encode(owner, out uint encodedOwner)) {
				Error("Can't encode TypeOrMethodDef token 0x{0:X8}.", owner.Raw);
				encodedOwner = 0;
			}
			var row = new RawGenericParamRow(gp.Number,
							(ushort)gp.Flags,
							encodedOwner,
							stringsHeap.Add(gp.Name),
							gp.Kind is null ? 0 : AddTypeDefOrRef(gp.Kind));
			genericParamInfos.Add(gp, row);
		}

		void AddGenericParamConstraints(IList<GenericParam>? gps) {
			if (gps is null)
				return;
			int count = gps.Count;
			for (int i = 0; i < count; i++) {
				var gp = gps[i];
				if (gp is null)
					continue;
				uint rid = genericParamInfos.Rid(gp);
				AddGenericParamConstraints(rid, gp.GenericParamConstraints);
			}
		}

		/// <summary>
		/// Adds generic parameter constraints
		/// </summary>
		/// <param name="gpRid">New rid of owner generic param</param>
		/// <param name="constraints">Its constraints</param>
		protected void AddGenericParamConstraints(uint gpRid, IList<GenericParamConstraint>? constraints) {
			if (constraints is null)
				return;
			int count = constraints.Count;
			for (int i = 0; i < count; i++)
				AddGenericParamConstraint(gpRid, constraints[i]);
		}

		/// <summary>
		/// Adds a generic parameter constraint
		/// </summary>
		/// <param name="gpRid">New rid of owner generic param</param>
		/// <param name="gpc">Generic parameter constraint</param>
		protected void AddGenericParamConstraint(uint gpRid, GenericParamConstraint? gpc) {
			if (gpc is null) {
				Error("GenericParamConstraint is null");
				return;
			}
			var row = new RawGenericParamConstraintRow(gpRid, AddTypeDefOrRef(gpc.Constraint));
			genericParamConstraintInfos.Add(gpc, row);
		}

		/// <summary>
		/// Adds a <c>InterfaceImpl</c> row
		/// </summary>
		/// <param name="typeDefRid">New rid of owner</param>
		/// <param name="ifaces">All interfaces</param>
		protected void AddInterfaceImpls(uint typeDefRid, IList<InterfaceImpl> ifaces) {
			int count = ifaces.Count;
			for (int i = 0; i < count; i++) {
				var iface = ifaces[i];
				if (iface is null)
					continue;
				var row = new RawInterfaceImplRow(typeDefRid,
							AddTypeDefOrRef(iface.Interface));
				interfaceImplInfos.Add(iface, row);
			}
		}

		/// <summary>
		/// Adds a <c>FieldLayout</c> row
		/// </summary>
		/// <param name="field">Owner field</param>
		protected void AddFieldLayout(FieldDef? field) {
			if (field is null || field.FieldOffset is null)
				return;
			var rid = GetRid(field);
			var row = new RawFieldLayoutRow(field.FieldOffset.Value, rid);
			fieldLayoutInfos.Add(field, row);
		}

		/// <summary>
		/// Adds a <c>FieldMarshal</c> row
		/// </summary>
		/// <param name="parent">New owner token</param>
		/// <param name="hfm">Owner</param>
		protected void AddFieldMarshal(MDToken parent, IHasFieldMarshal? hfm) {
			if (hfm is null || hfm.MarshalType is null)
				return;
			var fieldMarshal = hfm.MarshalType;
			if (!CodedToken.HasFieldMarshal.Encode(parent, out uint encodedParent)) {
				Error("Can't encode HasFieldMarshal token 0x{0:X8}.", parent.Raw);
				encodedParent = 0;
			}
			var row = new RawFieldMarshalRow(encodedParent,
						blobHeap.Add(MarshalBlobWriter.Write(module, fieldMarshal, this, OptimizeCustomAttributeSerializedTypeNames)));
			fieldMarshalInfos.Add(hfm, row);
		}

		/// <summary>
		/// Adds a <c>FieldRVA</c> row
		/// </summary>
		/// <param name="field">The field</param>
		protected void AddFieldRVA(FieldDef field) {
			Debug2.Assert(!isStandaloneDebugMetadata);
			if (NoFieldData)
				return;
			// The RVA of a field from another module is an address in that module
			bool isKeptData = field.RVA != 0 && KeepFieldRVA && !(field is FieldDefMD fieldMD && fieldMD.ReaderModule != module);
			if (isKeptData && CanKeepFieldRVA(field)) {
				uint rid = GetRid(field);
				var row = new RawFieldRVARow((uint)field.RVA, rid);
				fieldRVAInfos.Add(field, row);
			}
			else {
				if (field is null)
					return;
				var ivBytes = field.InitialValue;
				// RVA 0 is the image base, eg. C++/CLI's __ImageBase (its address is the module's address, its value is the
				// headers there): it's written at RVA 0 again if its value wasn't replaced. A field without a value has
				// no data either, but a field that was read without a FieldRVA row doesn't get one (the runtime doesn't
				// load its type, it would load it if it had a row).
				if (field.RVA == 0 && (ivBytes is null ? field.HasFieldRVA && !(field is FieldDefMD { IsFieldRVARowMissing: true }) : field is FieldDefMD md && md.IsInitialValueAtImageBase(ivBytes))) {
					fieldRVAInfos.Add(field, new RawFieldRVARow(0, GetRid(field)));
					return;
				}
				ByteArrayChunk? sharedData = null;
				RVA copiedDataRva = 0;
				if (ivBytes is null) {
					if (!field.HasFieldRVA || field.RVA == 0)
						return;
					// A read field's data is null if the size of its type is unknown (eg. .NET Framework's reference
					// assemblies CustomMarshalers.dll and ISymWrapper.dll have no TypeDefs for the types of their
					// fields) or if its RVA is invalid. Writing no FieldRVA row would lose the data and the runtime
					// wouldn't load the type.
					var readField = field as FieldDefMD;
					if (readField?.HasDataOfUnknownSize(out var dataRva) == true) {
						// Fields can share the data, don't copy it for each of them
						if (readField.ReaderModule == module && copiedFieldData.TryGetValue(dataRva, out sharedData))
							ivBytes = sharedData.Data;
						else
							ivBytes = readField.ReadDataOfUnknownSize();
						if (ivBytes is not null)
							Warning("Field '{0}' (0x{1:X8}) has data but the size of its type is unknown. {2} bytes were copied: all data up to the next known address.", field, field.MDToken.Raw, ivBytes.Length);
						copiedDataRva = dataRva;
					}
					else
						ivBytes = readField?.ReadInitialValueAgain();
					if (ivBytes is null) {
						// Not an error: the rest of the module can be used
						Warning("Field '{0}' (0x{1:X8}) has an RVA but no initial value, so it's written without an RVA: its value was set to null, the size of its type is unknown or its RVA is invalid. The runtime can't load its type. Set its InitialValue or clear HasFieldRVA.", field, field.MDToken.Raw);
						return;
					}
				}
				else {
					// Else CanKeepFieldRVA() has checked it
					if (!isKeptData)
						VerifyInitialValue(field, ivBytes, Error);
				}
				uint rid = GetRid(field);
				if (sharedData is not null) {
					fieldToInitialValue[field] = sharedData;
					fieldRVAInfos.Add(field, new RawFieldRVARow(0, rid));
					return;
				}

				uint alignment = Math.Max(ModuleWriterBase.DEFAULT_CONSTANTS_ALIGNMENT, field.GetDataAlignment());
				var iv = new ByteArrayChunk(ivBytes, alignment);
				// The runtime stores to the field's address in the image, so two fields can't share writable data
				if (field is FieldDefMD { IsOrigDataThreadLocal: true }) {
					if (ThreadLocalDataError is null)
						ThreadLocalConstants.Add(iv, alignment);
					else {
						Error("Field '{0}' (0x{1:X8}) has thread-local data. {2}", field, field.MDToken.Raw, ThreadLocalDataError);
						WritableConstants.Add(iv, alignment);
					}
				}
				else if (field is FieldDefMD { IsOrigDataWritable: true })
					WritableConstants.Add(iv, alignment);
				else
					iv = constants.Add(iv, alignment);
				fieldToInitialValue[field] = iv;
				if (copiedDataRva != 0 && ((FieldDefMD)field).ReaderModule == module)
					copiedFieldData[copiedDataRva] = iv;
				var row = new RawFieldRVARow(0, rid);
				fieldRVAInfos.Add(field, row);
			}
		}

		/// <summary>
		/// Called if <see cref="KeepFieldRVA"/> is <c>true</c>. Returns <c>false</c> if the field has a new value that needs a new RVA.
		/// Nothing is an error: the old data can still be used, and that was always done without checking the value.
		/// </summary>
		bool CanKeepFieldRVA(FieldDef field) {
			var rva = field.RVA;
			if (field is not FieldDefMD fieldMD) {
				if (field.InitialValue is byte[] userValue && !Utils.Equals(userValue, (module as ModuleDefMD)?.ReadDataAt(rva, userValue.Length)))
					Warning("Field '{0}' (0x{1:X8}) has an RVA ({2:X8}), so its initial value isn't written. Set its RVA to 0 if the initial value should be written.", field, field.MDToken.Raw, (uint)rva);
				return true;
			}
			// If the user changed the RVA, it's the address of the new data
			if ((uint)rva != fieldMD.OrigDataRva)
				return true;
			bool isNewValue = fieldMD.HasNewInitialValue(rva);
			// If only the type was changed, the field is a new view of the old data. Also if the type is smaller or needs another alignment.
			if (!isNewValue && !fieldMD.IsInitialValueSet)
				return true;
			var value = field.InitialValue;
			if (value is null) {
				// If it's not a new value, the original value can't be read
				if (isNewValue && field.HasFieldRVA)
					Warning("Field '{0}' (0x{1:X8}) has no initial value, so it keeps the old value. Clear HasFieldRVA if it should have no value.", field, field.MDToken.Raw);
				return !isNewValue || field.HasFieldRVA;
			}
			VerifyInitialValue(field, value, Warning);
			if (IsOriginalDataAligned(fieldMD, (uint)rva)) {
				if (!isNewValue)
					return true;
				if (CanUpdateData is not null && fieldMD.TryGetOrigDataLayout(out uint origSize, out _) && fieldMD.FitsInOrigData(value, rva, origSize) &&
					CanUpdateData(rva, origSize) && !IsUsedByAnotherField(fieldMD.ReaderModule, (uint)rva, origSize)) {
					// The rest of the old value is overwritten with zeros
					var data = new byte[origSize];
					Array.Copy(value, data, Math.Min(value.Length, data.Length));
					UpdatedFieldData.Add(new(rva, data));
					return true;
				}
			}
			if (fieldMD.IsOrigDataThreadLocal && ThreadLocalDataError is not null) {
				Warning("The new initial value of field '{0}' (0x{1:X8}) isn't written: it's thread-local data and doesn't fit in the old location. {2}", field, field.MDToken.Raw, ThreadLocalDataError);
				return true;
			}
			if (!module.IsILOnly)
				Warning("The initial value of field '{0}' (0x{1:X8}) can't be written over the old one, so it's written to a new address. Native code still uses the old address, and addresses in the value aren't relocated.", field, field.MDToken.Raw);
			return false;
		}

		// The old address is only aligned for the old type. The user could've changed the type, eg. to one with 8-byte elements.
		static bool IsOriginalDataAligned(FieldDefMD field, uint rva) {
			uint alignment = field.GetDataAlignment();
			return (rva & (alignment - 1)) == 0 || (field.TryGetOrigDataLayout(out _, out uint origAlignment) && alignment <= origAlignment);
		}

		// Fields with the same value usually share the data (eg. if the file was written by dnlib), and then the value of only one
		// of them must be changed
		bool IsUsedByAnotherField(ModuleDefMD readerModule, uint rva, uint size) {
			if (origFieldDataStarts is null || origFieldDataEnds is null) {
				var starts = new List<ulong>();
				var ends = new List<ulong>();
				uint rows = readerModule.TablesStream.FieldRVATable.Rows;
				for (uint rid = 1; rid <= rows; rid++) {
					if (!readerModule.TablesStream.TryReadFieldRVARow(rid, out var row) || row.RVA == 0)
						continue;
					if (readerModule.ResolveField(row.Field) is not FieldDefMD other || !other.TryGetOrigDataLayout(out uint otherSize, out _) || otherSize == 0)
						otherSize = 1;
					starts.Add(row.RVA);
					ends.Add((ulong)row.RVA + otherSize);
				}
				// Fields whose RVA was set by the user
				foreach (var type in allTypeDefs) {
					if (type is null)
						continue;
					foreach (var field in type.Fields) {
						if (field is null || field.RVA == 0 || (field is FieldDefMD fieldMD && (fieldMD.ReaderModule != readerModule || (uint)field.RVA == fieldMD.OrigDataRva)))
							continue;
						starts.Add((uint)field.RVA);
						ends.Add((ulong)field.RVA + Math.Max(1, field.GetFieldSize()));
					}
				}
				starts.Sort();
				ends.Sort();
				origFieldDataStarts = starts;
				origFieldDataEnds = ends;
			}
			// All data that starts before the end, without the data that ends before the start. One of them is this field.
			return CountLessThan(origFieldDataStarts, (ulong)rva + size) - CountLessThan(origFieldDataEnds, (ulong)rva + 1) > 1;
		}
		List<ulong>? origFieldDataStarts, origFieldDataEnds;

		static int CountLessThan(List<ulong> sorted, ulong value) {
			int lo = 0, hi = sorted.Count;
			while (lo < hi) {
				int mid = lo + (hi - lo) / 2;
				if (sorted[mid] < value)
					lo = mid + 1;
				else
					hi = mid;
			}
			return lo;
		}

		void VerifyInitialValue(FieldDef field, byte[] value, Action<string, object?[]> reportError) {
			if (!field.HasFieldRVA)
				CheckFlag(field, false, true, (uint)FieldAttributes.HasFieldRVA, "HasFieldRVA", FlagData.InitialValue);
			VerifyFieldSize(field, value.Length, reportError);
		}

		void VerifyFieldSize(FieldDef field, int size, Action<string, object?[]> reportError) {
			var type = field.FieldSig?.Type.RemovePinnedAndModifiers();
			if (type is null)
				reportError("Field '{0}' (0x{1:X8}) has an initial value but no type.", [field, field.MDToken.Raw]);
			else if (!field.GetFieldSize(out uint fieldSize)) {
				if (size != 0 && !CanHaveInitialValue(type))
					reportError("Field '{0}' (0x{1:X8}) initial value size != size of field type. The type can't have an initial value.", [field, field.MDToken.Raw]);
			}
			// The runtime ignores the extra bytes. A field that was read can have some, see FieldDefMD.InitialValue. If the user set
			// the value, they probably forgot to change the type.
			else if ((uint)size < fieldSize) {
				if (IsSmallInitialValueAllowed(field, type, size))
					Warning("Field '{0}' (0x{1:X8}) initial value has {2} bytes but the size of the field type is {3} bytes.", field, field.MDToken.Raw, size, fieldSize);
				else
					reportError("Field '{0}' (0x{1:X8}) initial value is smaller than the size of the field type.", [field, field.MDToken.Raw]);
			}
			else if (field.IsInitialValueSet && (uint)size > fieldSize && (uint)size > field.GetMaxFieldSize())
				Warning("Field '{0}' (0x{1:X8}) initial value has {2} bytes but the size of the field type is only {3} bytes. The field doesn't have the other bytes: change its type.", field, field.MDToken.Raw, size, fieldSize);
		}

		static TypeDef? GetTypeDef(TypeSig type) {
			var sig = type as TypeDefOrRefSig ?? (type as GenericInstSig)?.GenericType;
			return sig?.TypeDef ?? sig?.TypeRef?.Resolve();
		}

		// Checks a type whose size isn't known. The runtime doesn't load a type with such a field if it has a reference type.
		static bool CanHaveInitialValue(TypeSig type) {
			var td = GetTypeDef(type);
			return td is null ? type is ValueTypeSig or GenericInstSig { GenericType: ValueTypeSig } : td.IsValueType;
		}

		// Older versions of dnlib didn't calculate the size of all structs, so the user could only use the size in the
		// ClassLayout, or no data if there's no size. The size of a pointer was 4 bytes in an AnyCPU module. The runtime
		// loads the type if there's too little data.
		static bool IsSmallInitialValueAllowed(FieldDef field, TypeSig type, int size) {
			if (type.ElementType.GetPrimitiveSize(field.Module?.GetPointerSize(4) ?? 4) is >= 0 and int primitiveSize)
				return size >= primitiveSize;
			return size == 0 || GetTypeDef(type) is not { } td || !(td.IsSequentialLayout || td.IsExplicitLayout) ||
				td.ClassLayout is not { } classLayout || (uint)size >= classLayout.ClassSize;
		}

		/// <summary>
		/// Adds a <c>ImplMap</c> row
		/// </summary>
		/// <param name="parent">New owner token</param>
		/// <param name="mf">Owner</param>
		protected void AddImplMap(MDToken parent, IMemberForwarded? mf) {
			if (mf is null || mf.ImplMap is null)
				return;
			var implMap = mf.ImplMap;
			if (!CodedToken.MemberForwarded.Encode(parent, out uint encodedParent)) {
				Error("Can't encode MemberForwarded token 0x{0:X8}.", parent.Raw);
				encodedParent = 0;
			}
			var row = new RawImplMapRow((ushort)implMap.Attributes,
						encodedParent,
						stringsHeap.Add(implMap.Name),
						AddModuleRef(implMap.Module));
			implMapInfos.Add(mf, row);
		}

		/// <summary>
		/// Adds a <c>Constant</c> row
		/// </summary>
		/// <param name="parent">New owner token</param>
		/// <param name="hc">Owner</param>
		protected void AddConstant(MDToken parent, IHasConstant? hc) {
			if (hc is null || hc.Constant is null)
				return;
			var constant = hc.Constant;
			if (!CodedToken.HasConstant.Encode(parent, out uint encodedParent)) {
				Error("Can't encode HasConstant token 0x{0:X8}.", parent.Raw);
				encodedParent = 0;
			}
			var row = new RawConstantRow((byte)constant.Type, 0,
						encodedParent,
						blobHeap.Add(GetConstantValueAsByteArray(constant)));
			hasConstantInfos.Add(hc, row);
		}

		static readonly byte[] constantClassByteArray = new byte[4];
		static readonly byte[] constantDefaultByteArray = new byte[8];
		byte[] GetConstantValueAsByteArray(Constant constant) {
			var etype = constant.Type;
			var o = constant.Value;
			if (o is null) {
				// The runtime only reads the value if someone asks for it
				if (constant is ConstantMD constantMD && constantMD.GetUnknownValue() is byte[] unknownValue)
					return unknownValue;
				if (etype == ElementType.Class)
					return constantClassByteArray;
				// The CLR allows this type: there's no value, and reflection returns DBNull (no default value)
				if (etype == ElementType.Void)
					return Array2.Empty<byte>();
				Error("Constant is null");
				return constantDefaultByteArray;
			}

			var typeCode = Type.GetTypeCode(o.GetType());
			switch (typeCode) {
			case TypeCode.Boolean:
				VerifyConstantType(etype, ElementType.Boolean);
				return [(bool)o ? (byte)1 : (byte)0];

			case TypeCode.Char:
				VerifyConstantType(etype, ElementType.Char);
				return Utils.GetLittleEndianBytes((ushort)(char)o);

			case TypeCode.SByte:
				VerifyConstantType(etype, ElementType.I1);
				return [unchecked((byte)(sbyte)o)];

			case TypeCode.Byte:
				VerifyConstantType(etype, ElementType.U1);
				return [(byte)o];

			case TypeCode.Int16:
				VerifyConstantType(etype, ElementType.I2);
				return Utils.GetLittleEndianBytes(unchecked((ushort)(short)o));

			case TypeCode.UInt16:
				VerifyConstantType(etype, ElementType.U2);
				return Utils.GetLittleEndianBytes((ushort)o);

			case TypeCode.Int32:
				VerifyConstantType(etype, ElementType.I4);
				return Utils.GetLittleEndianBytes(unchecked((uint)(int)o));

			case TypeCode.UInt32:
				VerifyConstantType(etype, ElementType.U4);
				return Utils.GetLittleEndianBytes((uint)o);

			case TypeCode.Int64:
				VerifyConstantType(etype, ElementType.I8);
				return Utils.GetLittleEndianBytes(unchecked((ulong)(long)o));

			case TypeCode.UInt64:
				VerifyConstantType(etype, ElementType.U8);
				return Utils.GetLittleEndianBytes((ulong)o);

			case TypeCode.Single:
				VerifyConstantType(etype, ElementType.R4);
				return Utils.GetLittleEndianBytes((float)o);

			case TypeCode.Double:
				VerifyConstantType(etype, ElementType.R8);
				return Utils.GetLittleEndianBytes((double)o);

			case TypeCode.String:
				VerifyConstantType(etype, ElementType.String);
				return Utils.GetUtf16Bytes((string)o);

			default:
				Error("Invalid constant type: {0}", typeCode);
				return constantDefaultByteArray;
			}
		}

		void VerifyConstantType(ElementType realType, ElementType expectedType) {
			if (realType != expectedType)
				Error("Constant value's type is the wrong type: {0} != {1}", realType, expectedType);
		}

		/// <summary>
		/// Adds a <c>DeclSecurity</c> row
		/// </summary>
		/// <param name="parent">New owner token</param>
		/// <param name="declSecurities">All <c>DeclSecurity</c> rows</param>
		protected void AddDeclSecurities(MDToken parent, IList<DeclSecurity>? declSecurities) {
			if (declSecurities is null)
				return;
			if (!CodedToken.HasDeclSecurity.Encode(parent, out uint encodedParent)) {
				Error("Can't encode HasDeclSecurity token 0x{0:X8}.", parent.Raw);
				encodedParent = 0;
			}
			var bwctx = AllocBinaryWriterContext();
			int count = declSecurities.Count;
			for (int i = 0; i < count; i++) {
				var decl = declSecurities[i];
				if (decl is null)
					continue;
				// A blob that couldn't be read is written as it is
				var blob = decl.RawData;
				if (blob is not null) {
					if (decl.SecurityAttributes.Count > 0)
						Error("Raw DeclSecurity blob contains security attributes");
				}
				else
					blob = DeclSecurityWriter.Write(module, decl.SecurityAttributes, this, OptimizeCustomAttributeSerializedTypeNames, bwctx);
				var row = new RawDeclSecurityRow((short)decl.Action, encodedParent, blobHeap.Add(blob));
				declSecurityInfos.Add(decl, row);
			}
			Free(ref bwctx);
		}

		/// <summary>
		/// Adds <c>MethodSemantics</c> rows
		/// </summary>
		/// <param name="evt">Event</param>
		protected void AddMethodSemantics(EventDef? evt) {
			if (evt is null) {
				Error("Event is null");
				return;
			}
			uint rid = GetRid(evt);
			if (rid == 0)
				return;
			var token = new MDToken(Table.Event, rid);
			var otherMethods = evt.OtherMethods;
			bool skipRemoved = evt is EventDefMD { WasMovedBeforeRead: true };
			AddMethodSemantics(token, evt.AddMethod, MethodSemanticsAttributes.AddOn, skipRemoved);
			AddMethodSemantics(token, evt.RemoveMethod, MethodSemanticsAttributes.RemoveOn, skipRemoved);
			AddMethodSemantics(token, evt.InvokeMethod, MethodSemanticsAttributes.Fire, skipRemoved);
			AddMethodSemantics(token, otherMethods, MethodSemanticsAttributes.Other, skipRemoved);
		}

		/// <summary>
		/// Adds <c>MethodSemantics</c> rows
		/// </summary>
		/// <param name="prop">Property</param>
		protected void AddMethodSemantics(PropertyDef? prop) {
			if (prop is null) {
				Error("Property is null");
				return;
			}
			uint rid = GetRid(prop);
			if (rid == 0)
				return;
			var token = new MDToken(Table.Property, rid);
			var otherMethods = prop.OtherMethods;
			bool skipRemoved = prop is PropertyDefMD { WasMovedBeforeRead: true };
			AddMethodSemantics(token, prop.GetMethods, MethodSemanticsAttributes.Getter, skipRemoved);
			AddMethodSemantics(token, prop.SetMethods, MethodSemanticsAttributes.Setter, skipRemoved);
			AddMethodSemantics(token, otherMethods, MethodSemanticsAttributes.Other, skipRemoved);
		}

		void AddMethodSemantics(MDToken owner, IList<MethodDef>? methods, MethodSemanticsAttributes attrs, bool skipRemoved) {
			if (methods is null)
				return;
			int count = methods.Count;
			for (int i = 0; i < count; i++)
				AddMethodSemantics(owner, methods[i], attrs, skipRemoved);
		}

		void AddMethodSemantics(MDToken owner, MethodDef? method, MethodSemanticsAttributes flags, bool skipRemoved) {
			if (method is null)
				return;
			if (skipRemoved && !IsDefinedInModule(method)) {
				Warning("Method '{0}' was removed from the module but it's an accessor of a property or an event. The property or event is written without it.", method);
				return;
			}
			uint methodRid = GetRid(method);
			if (methodRid == 0)
				return;
			if (!CodedToken.HasSemantic.Encode(owner, out uint encodedOwner)) {
				Error("Can't encode HasSemantic token 0x{0:X8}.", owner.Raw);
				encodedOwner = 0;
			}
			var row = new RawMethodSemanticsRow((ushort)flags, methodRid, encodedOwner);
			methodSemanticsInfos.Add(method, row);
		}

		// false if the method is in another module, or if it or a type that it mentions was removed
		bool IsDefinedInModule(IMethodDefOrRef? method) {
			if (method is MethodDef md)
				return md.Module == module;
			if (method is not MemberRef mr)
				return true;
			var recursionCounter = new RecursionCounter();
			var isDefined = mr.Class switch {
				MethodDef parent => parent.Module == module,
				ITypeDefOrRef type => IsDefinedInModule(type, ref recursionCounter),
				_ => true,
			};
			return isDefined && IsDefinedInModule(mr.MethodSig, ref recursionCounter);
		}

		bool IsDefinedInModule(ITypeDefOrRef? type, ref RecursionCounter recursionCounter) =>
			type switch {
				TypeDef td => td.Module == module,
				TypeSpec ts => IsDefinedInModule(ts.TypeSig, ref recursionCounter),
				_ => true,
			};

		bool IsDefinedInModule(MethodSig? sig, ref RecursionCounter recursionCounter) {
			if (sig is null)
				return true;
			if (!IsDefinedInModule(sig.RetType, ref recursionCounter))
				return false;
			foreach (var type in sig.Params) {
				if (!IsDefinedInModule(type, ref recursionCounter))
					return false;
			}
			return true;
		}

		bool IsDefinedInModule(TypeSig? type, ref RecursionCounter recursionCounter) {
			// Too deep nesting is an error when the signature is written
			if (type is null || !recursionCounter.Increment())
				return true;
			bool result = type switch {
				TypeDefOrRefSig tdr => IsDefinedInModule(tdr.TypeDefOrRef, ref recursionCounter),
				ModifierSig modifier => IsDefinedInModule(modifier.Modifier, ref recursionCounter) && IsDefinedInModule(modifier.Next, ref recursionCounter),
				FnPtrSig fnPtr => IsDefinedInModule(fnPtr.MethodSig, ref recursionCounter),
				GenericInstSig gis => IsDefinedInModule(gis.GenericType, ref recursionCounter),
				_ => IsDefinedInModule(type.Next, ref recursionCounter),
			};
			if (result && type is GenericInstSig { GenericArguments: var args }) {
				foreach (var arg in args) {
					if (!IsDefinedInModule(arg, ref recursionCounter)) {
						result = false;
						break;
					}
				}
			}
			recursionCounter.Decrement();
			return result;
		}

		void AddMethodImpls(MethodDef method, IList<MethodOverride>? overrides) {
			if (overrides is null)
				return;
			if (method.DeclaringType is null) {
				Error("Method declaring type is null");
				return;
			}
			if (overrides.Count != 0) {
				uint rid = GetRid(method.DeclaringType);
				int count = overrides.Count;
				for (int i = 0; i < count; i++) {
					var ovr = overrides[i];
					// If the body is a MemberRef, the override could've been lost before if the method had been changed
					if ((method is MethodDefMD { WasMovedBeforeRead: true } || ovr.MethodBody is MemberRef) &&
						(!IsDefinedInModule(ovr.MethodBody) || !IsDefinedInModule(ovr.MethodDeclaration))) {
						Warning("Method '{0}' overrides '{1}', which was removed from the module or uses a type that was removed. The method is written without the override.", method, ovr.MethodDeclaration);
						continue;
					}
					var row = new RawMethodImplRow(rid,
								AddMethodDefOrRef(ovr.MethodBody),
								AddMethodDefOrRef(ovr.MethodDeclaration));
					methodImplInfos.Add(method, row);
				}
			}
		}

		/// <summary>
		/// Adds a <c>ClassLayout</c> row
		/// </summary>
		/// <param name="type">Type</param>
		protected void AddClassLayout(TypeDef? type) {
			if (type is null || type.ClassLayout is null)
				return;
			var rid = GetRid(type);
			var classLayout = type.ClassLayout;
			var row = new RawClassLayoutRow(classLayout.PackingSize, classLayout.ClassSize, rid);
			classLayoutInfos.Add(type, row);
		}

		void AddResources(ResourceCollection resources) {
			if (NoDotNetResources)
				return;
			if (resources is null)
				return;
			int count = resources.Count;
			for (int i = 0; i < count; i++)
				AddResource(resources[i]);
		}

		void AddResource(Resource resource) {
			Debug2.Assert(!NoDotNetResources);
			if (resource is EmbeddedResource er) {
				AddEmbeddedResource(er);
				return;
			}

			if (resource is AssemblyLinkedResource alr) {
				AddAssemblyLinkedResource(alr);
				return;
			}

			if (resource is LinkedResource lr) {
				AddLinkedResource(lr);
				return;
			}

			if (resource is null)
				Error("Resource is null");
			else
				Error("Invalid resource type: '{0}'.", resource.GetType());
		}

		uint AddEmbeddedResource(EmbeddedResource er) {
			Debug2.Assert(!isStandaloneDebugMetadata);
			Debug2.Assert(!NoDotNetResources);
			if (er is null) {
				Error("EmbeddedResource is null");
				return 0;
			}
			if (manifestResourceInfos.TryGetRid(er, out uint rid))
				return rid;
			var row = new RawManifestResourceRow(netResources.NextOffset,
						(uint)er.Attributes,
						stringsHeap.Add(er.Name),
						0);
			rid = tablesHeap.ManifestResourceTable.Add(row);
			manifestResourceInfos.Add(er, rid);
			embeddedResourceToByteArray[er] = netResources.Add(er.CreateReader());
			AddCustomAttributes(Table.ManifestResource, rid, er);
			AddCustomDebugInformationList(Table.ManifestResource, rid, er);
			return rid;
		}

		uint AddAssemblyLinkedResource(AssemblyLinkedResource alr) {
			Debug2.Assert(!NoDotNetResources);
			if (alr is null) {
				Error("AssemblyLinkedResource is null");
				return 0;
			}
			if (manifestResourceInfos.TryGetRid(alr, out uint rid))
				return rid;
			var row = new RawManifestResourceRow(alr.Offset ?? 0,
						(uint)alr.Attributes,
						stringsHeap.Add(alr.Name),
						AddImplementation(alr.Assembly));
			rid = tablesHeap.ManifestResourceTable.Add(row);
			manifestResourceInfos.Add(alr, rid);
			AddCustomAttributes(Table.ManifestResource, rid, alr);
			AddCustomDebugInformationList(Table.ManifestResource, rid, alr);
			return rid;
		}

		uint AddLinkedResource(LinkedResource lr) {
			Debug2.Assert(!NoDotNetResources);
			if (lr is null) {
				Error("LinkedResource is null");
				return 0;
			}
			if (manifestResourceInfos.TryGetRid(lr, out uint rid))
				return rid;
			// If the file is a module, it's the offset of the data in the module's resources. Mono uses it, the CLR
			// looks up the name in the module.
			var row = new RawManifestResourceRow(lr.Offset ?? 0,
						(uint)lr.Attributes,
						stringsHeap.Add(lr.Name),
						AddImplementation(lr.File));
			rid = tablesHeap.ManifestResourceTable.Add(row);
			manifestResourceInfos.Add(lr, rid);
			AddCustomAttributes(Table.ManifestResource, rid, lr);
			AddCustomDebugInformationList(Table.ManifestResource, rid, lr);
			return rid;
		}

		/// <summary>
		/// Adds a <c>File</c> row
		/// </summary>
		/// <param name="file">File</param>
		/// <returns>Its new rid</returns>
		protected uint AddFile(FileDef? file) {
			if (file is null) {
				Error("FileDef is null");
				return 0;
			}
			if (fileDefInfos.TryGetRid(file, out uint rid))
				return rid;
			// The hash is of another file (module or resource) which isn't available here so it's written as is
			var row = new RawFileRow((uint)file.Flags,
						stringsHeap.Add(file.Name),
						blobHeap.Add(file.HashValue));
			rid = tablesHeap.FileTable.Add(row);
			fileDefInfos.Add(file, rid);
			AddCustomAttributes(Table.File, rid, file);
			AddCustomDebugInformationList(Table.File, rid, file);
			return rid;
		}

		/// <summary>
		/// Adds a <c>ExportedType</c> row
		/// </summary>
		/// <param name="et">Exported type</param>
		/// <returns>Its new rid</returns>
		protected uint AddExportedType(ExportedType? et) {
			if (et is null) {
				Error("ExportedType is null");
				return 0;
			}
			if (exportedTypeInfos.TryGetRid(et, out uint rid)) {
				if (rid == 0)
					Error("ExportedType 0x{0:X8} has an infinite Implementation loop.", et.MDToken.Raw);
				return rid;
			}
			exportedTypeInfos.Add(et, 0);   // Prevent inf recursion

			// Add the ExportedTypes in the Implementation chain without recursing, outermost first,
			// or a long chain could overflow the stack. The rows are added in the same order
			// as if we had recursed.
			List<ExportedType>? decls = null;
			var decl = et.Implementation as ExportedType;
			while (decl is not null && !exportedTypeInfos.Exists(decl)) {
				exportedTypeInfos.Add(decl, 0); // Prevent inf recursion
				decls ??= [];
				decls.Add(decl);
				decl = decl.Implementation as ExportedType;
			}
			if (decls is not null) {
				for (int i = decls.Count - 1; i >= 0; i--)
					AddExportedTypeRow(decls[i]);
			}
			return AddExportedTypeRow(et);
		}

		uint AddExportedTypeRow(ExportedType et) {
			// TypeDefId is a token in another module's TypeDef table, not this module's, so it's written as is
			var row = new RawExportedTypeRow((uint)et.Attributes,
						et.TypeDefId,
						stringsHeap.Add(et.TypeName),
						stringsHeap.Add(et.TypeNamespace),
						AddImplementation(et.Implementation));
			uint rid = tablesHeap.ExportedTypeTable.Add(row);
			exportedTypeInfos.SetRid(et, rid);
			AddCustomAttributes(Table.ExportedType, rid, et);
			AddCustomDebugInformationList(Table.ExportedType, rid, et);
			return rid;
		}

		/// <summary>
		/// Gets a #Blob offset of a type signature
		/// </summary>
		/// <param name="ts">Type sig</param>
		/// <param name="extraData">Extra data to append the signature if
		/// <see cref="PreserveExtraSignatureData"/> is <c>true</c>.</param>
		/// <returns>#Blob offset</returns>
		protected uint GetSignature(TypeSig? ts, byte[]? extraData) {
			byte[]? blob;
			if (ts is null) {
				Error("TypeSig is null");
				blob = null;
			}
			else if (ts.IsInvalid) {
				// It couldn't be read (invalid metadata) or the user passed in null
				Error("TypeSig is invalid");
				blob = null;
			}
			else {
				var bwctx = AllocBinaryWriterContext();
				blob = SignatureWriter.Write(this, ts, bwctx);
				Free(ref bwctx);
			}
			AppendExtraData(ref blob, extraData);
			return blobHeap.Add(blob);
		}

		/// <summary>
		/// Gets a #Blob offset of a calling convention signature
		/// </summary>
		/// <param name="sig">Signature</param>
		/// <returns>#Blob offset</returns>
		protected uint GetSignature(CallingConventionSig? sig) {
			if (sig is null) {
				Error("CallingConventionSig is null");
				return 0;
			}
			if (sig.IsInvalid) {
				// It couldn't be read (invalid metadata) or the user passed in null
				Error("CallingConventionSig is invalid");
				return 0;
			}

			var bwctx = AllocBinaryWriterContext();
			var blob = SignatureWriter.Write(this, sig, bwctx);
			Free(ref bwctx);
			AppendExtraData(ref blob, sig.ExtraData);
			return blobHeap.Add(blob);
		}

		void AppendExtraData([NotNullIfNotNull(nameof(blob))] ref byte[]? blob, byte[]? extraData) {
			if (PreserveExtraSignatureData && extraData is not null && extraData.Length > 0) {
				int blen = blob is null ? 0 : blob.Length;
				Array.Resize(ref blob, blen + extraData.Length);
				Array.Copy(extraData, 0, blob, blen, extraData.Length);
			}
		}

		/// <summary>
		/// Adds a <c>CustomAttribute</c> row
		/// </summary>
		/// <param name="table">Owner table</param>
		/// <param name="rid">New owner rid</param>
		/// <param name="hca">Onwer</param>
		protected void AddCustomAttributes(Table table, uint rid, IHasCustomAttribute hca) {
			// Checked first: it doesn't create the collection of a row that was read from a file and
			// has no custom attributes (most rows)
			if (!hca.HasCustomAttributes)
				return;
			var caList = hca.CustomAttributes;
			if (caList.Count == 0)
				return;
			if (IsSharedRowInstance(hca) && !AddSharedRowDataOwner(caList, rid))
				return;

			// Adding a custom attribute can add a new row (eg. a TypeRef via the ctor's MemberRef) that
			// has custom attributes too, which can add another such row, etc. Adding them recursively
			// could overflow the stack, so the nested owners are queued and added here in a loop.
			if (addingCustomAttributes) {
				(pendingCustomAttributes ??= new()).Enqueue(new PendingCustomAttributes(table, rid, caList));
				return;
			}
			addingCustomAttributes = true;
			// The attributes' errors aren't errors of the row that is being created
			bool wasCreating = isCreatingPreservedRow;
			isCreatingPreservedRow = false;
			try {
				AddCustomAttributes(table, rid, caList);
				if (pendingCustomAttributes is not null) {
					while (pendingCustomAttributes.Count != 0) {
						var info = pendingCustomAttributes.Dequeue();
						AddCustomAttributes(info.table, info.rid, info.caList);
					}
				}
			}
			finally {
				isCreatingPreservedRow = wasCreating;
				addingCustomAttributes = false;
				pendingCustomAttributes?.Clear();
			}
		}

		/// <summary>
		/// Checks if <paramref name="obj"/> is an instance of a row that can be represented by more than one
		/// instance (one per generic parameter context). All such instances share the row's custom attributes
		/// and custom debug infos, and they're written to the same new row if their signatures are identical.
		/// </summary>
		/// <param name="obj">Object</param>
		static bool IsSharedRowInstance(object obj) =>
			obj is TypeSpecMD or MemberRefMD or MethodSpecMD or StandAloneSigMD;

		/// <summary>
		/// Records that <paramref name="data"/> (shared row data) is added to new owner row <paramref name="rid"/>
		/// </summary>
		/// <param name="data">Shared custom attributes or custom debug infos</param>
		/// <param name="rid">New owner rid</param>
		/// <returns><c>true</c> if it should be added, <c>false</c> if it's already been added to this row</returns>
		bool AddSharedRowDataOwner(object data, uint rid) {
			if (!sharedRowDataOwners.TryGetValue(data, out var owners))
				sharedRowDataOwners.Add(data, owners = []);
			return owners.Add(rid);
		}

		readonly struct PendingCustomAttributes {
			public readonly Table table;
			public readonly uint rid;
			public readonly CustomAttributeCollection caList;
			public PendingCustomAttributes(Table table, uint rid, CustomAttributeCollection caList) {
				this.table = table;
				this.rid = rid;
				this.caList = caList;
			}
		}

		void AddCustomAttributes(Table table, uint rid, CustomAttributeCollection caList) {
			var token = new MDToken(table, rid);
			int count = caList.Count;
			for (int i = 0; i < count; i++)
				AddCustomAttribute(token, caList[i]);
		}

		void AddCustomAttribute(MDToken token, CustomAttribute? ca) {
			if (ca is null) {
				Error("Custom attribute is null");
				return;
			}
			// Eg. a new type reference with custom attributes that is first used by the Windows PDB writer, or by
			// a GetToken() call after the tables have been created
			if (customAttributeInfos.IsSorted) {
				Error("Custom attribute {0} of row 0x{1:X8} can't be added, the CustomAttribute table has already been created", ca.TypeFullName, token.Raw);
				return;
			}
			if (!CodedToken.HasCustomAttribute.Encode(token, out uint encodedToken)) {
				Error("Can't encode HasCustomAttribute token 0x{0:X8}.", token.Raw);
				encodedToken = 0;
			}
			hasUnusedAttributeError = false;
			if (isAddingUnusedAttributes && !IsDefinedInModule(ca.Constructor as IMethodDefOrRef)) {
				Warning("The type of custom attribute '{0}' was removed. The attribute isn't written.", ca.TypeFullName);
				return;
			}
			var bwctx = AllocBinaryWriterContext();
			var caBlob = CustomAttributeWriter.Write(this, ca, bwctx);
			Free(ref bwctx);
			var row = new RawCustomAttributeRow(encodedToken,
						AddCustomAttributeType(ca.Constructor),
						blobHeap.Add(caBlob));
			if (hasUnusedAttributeError)
				return;
			customAttributeInfos.Add(ca, row);
		}

		void AddCustomDebugInformationList(MethodDef method, uint rid, uint localVarSigToken) {
			Debug2.Assert(debugMetadata is not null);
			if (debugMetadata is null)
				return;
			var serializerMethodContext = AllocSerializerMethodContext();
			serializerMethodContext.SetBody(method);
			if (method.CustomDebugInfos.Count != 0)
				AddCustomDebugInformationCore(serializerMethodContext, Table.Method, rid, method.CustomDebugInfos);
			AddMethodDebugInformation(method, rid, localVarSigToken);
			Free(ref serializerMethodContext);
		}

		void AddMethodDebugInformation(MethodDef method, uint rid, uint localVarSigToken) {
			Debug2.Assert(debugMetadata is not null);
			var body = method.Body;
			if (body is null)
				return;

			GetSingleDocument(body, out var singleDoc, out var firstDoc, out bool hasNoSeqPoints);
			if (hasNoSeqPoints)
				return;
			if (firstDoc is null) {
				Error("PDB document is null");
				return;
			}

			var bwctx = AllocBinaryWriterContext();
			var outStream = bwctx.OutStream;
			var writer = bwctx.Writer;
			outStream.SetLength(0);
			outStream.Position = 0;

			writer.WriteCompressedUInt32(MDToken.ToRID(localVarSigToken));
			if (singleDoc is null)
				writer.WriteCompressedUInt32(AddPdbDocument(firstDoc));

			var instrs = body.Instructions;
			var currentDoc = firstDoc;
			uint ilOffset = uint.MaxValue;
			int line = -1, column = 0;
			uint instrOffset = 0;
			Instruction? instr;
			// A null instruction isn't written by the method body writer
			for (int i = 0; i < instrs.Count; i++, instrOffset += (uint)(instr?.GetSize() ?? 0)) {
				instr = instrs[i];
				var seqPoint = body.GetSequencePoint(instr);
				if (seqPoint is null)
					continue;
				// Only this sequence point is skipped (like the Windows PDB writer does)
				if (seqPoint.Document is null) {
					Error("PDB document is null");
					continue;
				}
				if (currentDoc != seqPoint.Document) {
					// document-record

					currentDoc = seqPoint.Document;
					writer.WriteCompressedUInt32(0);
					writer.WriteCompressedUInt32(AddPdbDocument(currentDoc));
				}

				// SequencePointRecord

				if (ilOffset == uint.MaxValue)
					writer.WriteCompressedUInt32(instrOffset);
				else
					writer.WriteCompressedUInt32(instrOffset - ilOffset);
				ilOffset = instrOffset;

				// Like DiaSymReader and Pdb2Pdb, a start line of 0xFEEFEE is a hidden sequence point, whatever the end line is
				if (seqPoint.StartLine == SequencePointConstants.HIDDEN_LINE) {
					// hidden-sequence-point-record

					writer.WriteCompressedUInt32(0);
					writer.WriteCompressedUInt32(0);
				}
				else {
					// sequence-point-record

					GetSequencePointLinesAndColumns(seqPoint, out int startLine, out int startColumn, out int endLine, out int endColumn);
					if (line >= 0 && !IsCompressedInt32(startLine - line)) {
						Error("Sequence point start line {0} can't be encoded after start line {1}, writing a hidden sequence point", startLine, line);
						writer.WriteCompressedUInt32(0);
						writer.WriteCompressedUInt32(0);
						continue;
					}

					uint dlines = (uint)(endLine - startLine);
					int dcolumns = endColumn - startColumn;
					writer.WriteCompressedUInt32(dlines);
					if (dlines == 0)
						writer.WriteCompressedUInt32((uint)dcolumns);
					else
						writer.WriteCompressedInt32(dcolumns);

					if (line < 0) {
						writer.WriteCompressedUInt32((uint)startLine);
						writer.WriteCompressedUInt32((uint)startColumn);
					}
					else {
						writer.WriteCompressedInt32(startLine - line);
						writer.WriteCompressedInt32(startColumn - column);
					}
					line = startLine;
					column = startColumn;
				}
			}

			var seqPointsBlob = outStream.ToArray();
			var row = new RawMethodDebugInformationRow(singleDoc is null ? 0 : AddPdbDocument(singleDoc), debugMetadata.blobHeap.Add(seqPointsBlob));
			debugMetadata.tablesHeap.MethodDebugInformationTable[rid] = row;
			Free(ref bwctx);
		}

		static bool IsCompressedInt32(int value) => value is >= -0x10000000 and <= 0x0FFFFFFF;

		/// <summary>
		/// Gets the lines and columns of a non-hidden sequence point, changed to values that can be written to a
		/// portable PDB. Invalid values are errors and are fixed like Microsoft's Pdb2Pdb does it.
		/// </summary>
		void GetSequencePointLinesAndColumns(SequencePoint seqPoint, out int startLine, out int startColumn, out int endLine, out int endColumn) {
			// Spec: lines are in [0, 0x20000000) and not 0xFEEFEE, columns are in [0, 0x10000), the end line is
			// >= the start line, and if they're equal, the end column is > the start column.
			const int MaxLine = 0x1FFFFFFF;
			const int MaxColumn = ushort.MaxValue;
			startLine = seqPoint.StartLine;
			startColumn = seqPoint.StartColumn;
			endLine = seqPoint.EndLine;
			endColumn = seqPoint.EndColumn;
			Debug2.Assert(startLine != SequencePointConstants.HIDDEN_LINE);

			if (unchecked((uint)startLine) > MaxLine || unchecked((uint)endLine) > MaxLine || endLine == SequencePointConstants.HIDDEN_LINE ||
				unchecked((uint)startColumn) > MaxColumn || unchecked((uint)endColumn) > MaxColumn ||
				endLine < startLine || (endLine == startLine && endColumn < startColumn)) {
				Error("Invalid sequence point: start line {0}, start column {1}, end line {2}, end column {3}", startLine, startColumn, endLine, endColumn);
				// Like Pdb2Pdb: a negative value becomes 0, a too big value becomes the biggest valid value, and
				// an end before the start becomes the start. Pdb2Pdb writes an end line of 0xFEEFEE as it is,
				// but that's not a valid line, so it becomes the line before it.
				startLine = FixValue(startLine, MaxLine);
				endLine = Math.Max(startLine, FixValue(endLine, MaxLine));
				if (endLine == SequencePointConstants.HIDDEN_LINE)
					endLine--;
				startColumn = FixValue(startColumn, MaxColumn);
				endColumn = FixValue(endColumn, MaxColumn);
				if (endLine == startLine && endColumn < startColumn)
					endColumn = startColumn;
			}

			// 0xFFFF is a valid column, but System.Reflection.Metadata before .NET 12 rejects it and then reads no sequence
			// point of the method. Roslyn also writes 0xFFFE.
			const int MaxWrittenColumn = MaxColumn - 1;
			startColumn = Math.Min(startColumn, MaxWrittenColumn);
			endColumn = Math.Min(endColumn, MaxWrittenColumn);

			if (endLine == startLine && endColumn == startColumn) {
				// Only hidden sequence points can have zero width: (0, 0) is the hidden-sequence-point-record.
				// Do what Microsoft's Pdb2Pdb does: (line, 0, line, 0) (written by eg. C++/CLI) is the whole
				// line, anything else gets a width of one column. The biggest column has no next column, so it
				// starts one column earlier.
				if (startColumn == 0)
					endColumn = MaxWrittenColumn;
				else if (startColumn == MaxWrittenColumn) {
					startColumn = MaxWrittenColumn - 1;
					endColumn = MaxWrittenColumn;
				}
				else
					endColumn = startColumn + 1;
			}
		}

		static int FixValue(int value, int max) => value < 0 ? 0 : value > max ? max : value;

		static void GetSingleDocument(CilBody body, out PdbDocument? singleDoc, out PdbDocument? firstDoc, out bool hasNoSeqPoints) {
			var instrs = body.Instructions;
			int docCount = 0;
			singleDoc = null;
			firstDoc = null;
			hasNoSeqPoints = true;
			for (int i = 0; i < instrs.Count; i++) {
				var seqPt = body.GetSequencePoint(instrs[i]);
				if (seqPt is null)
					continue;
				hasNoSeqPoints = false;
				var doc = seqPt.Document;
				if (doc is null)
					continue;
				firstDoc ??= doc;
				if (singleDoc != doc) {
					singleDoc = doc;
					docCount++;
					if (docCount > 1)
						break;
				}
			}
			if (docCount != 1)
				singleDoc = null;
		}

		/// <summary>
		/// Adds a <c>CustomDebugInformation</c> row
		/// </summary>
		/// <param name="table">Owner table</param>
		/// <param name="rid">New owner rid</param>
		/// <param name="hcdi">Onwer</param>
		protected void AddCustomDebugInformationList(Table table, uint rid, IHasCustomDebugInformation hcdi) {
			Debug2.Assert(table != Table.Method);
			if (debugMetadata is null)
				return;
			var cdis = hcdi.CustomDebugInfos;
			if (cdis.Count == 0)
				return;
			if (IsSharedRowInstance(hcdi) && !AddSharedRowDataOwner(cdis, rid))
				return;
			var serializerMethodContext = AllocSerializerMethodContext();
			serializerMethodContext.SetBody(null);
			AddCustomDebugInformationCore(serializerMethodContext, table, rid, cdis);
			Free(ref serializerMethodContext);
		}

		void AddCustomDebugInformationList(Table table, uint rid, IList<PdbCustomDebugInfo> cdis) {
			Debug2.Assert(table != Table.Method);
			if (debugMetadata is null)
				return;
			if (cdis.Count == 0)
				return;
			var serializerMethodContext = AllocSerializerMethodContext();
			serializerMethodContext.SetBody(null);
			AddCustomDebugInformationCore(serializerMethodContext, table, rid, cdis);
			Free(ref serializerMethodContext);
		}

		void AddCustomDebugInformationCore(SerializerMethodContext serializerMethodContext, Table table, uint rid, IList<PdbCustomDebugInfo> cdis) {
			Debug2.Assert(debugMetadata is not null);
			Debug2.Assert(cdis.Count != 0);

			var token = new MDToken(table, rid);
			// Eg. a new type reference with custom debug info that is first used by a GetToken() call after the
			// tables have been created, see AddCustomAttribute()
			if (debugMetadata.customDebugInfos.IsSorted) {
				Error("Custom debug info of row 0x{0:X8} can't be added, the CustomDebugInformation table has already been created", token.Raw);
				return;
			}
			if (!CodedToken.HasCustomDebugInformation.Encode(token, out uint encodedToken)) {
				Error("Couldn't encode HasCustomDebugInformation token 0x{0:X8}.", token.Raw);
				return;
			}

			for (int i = 0; i < cdis.Count; i++) {
				var cdi = cdis[i];
				if (cdi is null) {
					Error("Custom debug info is null");
					continue;
				}

				AddCustomDebugInformation(serializerMethodContext, token.Raw, encodedToken, cdi);
			}
		}

		void AddCustomDebugInformation(SerializerMethodContext serializerMethodContext, uint token, uint encodedToken, PdbCustomDebugInfo cdi) {
			Debug2.Assert(debugMetadata is not null);

			// These add a row to the StateMachineMethod table, which only has methods
			if (cdi.Kind is PdbCustomDebugInfoKind.AsyncMethod or PdbCustomDebugInfoKind.IteratorMethod or PdbCustomDebugInfoKind.StateMachineTypeName &&
				new MDToken(token).Table != Table.Method) {
				Error("Custom debug info {0} is only allowed on a method", cdi.Kind);
				return;
			}

			switch (cdi.Kind) {
			case PdbCustomDebugInfoKind.UsingGroups:
			case PdbCustomDebugInfoKind.ForwardMethodInfo:
			case PdbCustomDebugInfoKind.ForwardModuleInfo:
			case PdbCustomDebugInfoKind.DynamicLocals:
			case PdbCustomDebugInfoKind.TupleElementNames:
			case PdbCustomDebugInfoKind.SourceServer:
				// These are Windows PDB CDIs
				Error("Unsupported custom debug info {0}", cdi.Kind);
				break;

			case PdbCustomDebugInfoKind.StateMachineHoistedLocalScopes:
				// Roslyn's expression evaluator throws if the blob is empty
				if (((PdbStateMachineHoistedLocalScopesCustomDebugInfo)cdi).Scopes.Count != 0)
					AddCustomDebugInformationCore(serializerMethodContext, encodedToken, cdi, cdi.Guid);
				break;

			case PdbCustomDebugInfoKind.EditAndContinueLocalSlotMap:
			case PdbCustomDebugInfoKind.EditAndContinueLambdaMap:
			case PdbCustomDebugInfoKind.Unknown:
			case PdbCustomDebugInfoKind.TupleElementNames_PortablePdb:
			case PdbCustomDebugInfoKind.DefaultNamespace:
			case PdbCustomDebugInfoKind.DynamicLocalVariables:
			case PdbCustomDebugInfoKind.EmbeddedSource:
			case PdbCustomDebugInfoKind.SourceLink:
			case PdbCustomDebugInfoKind.CompilationMetadataReferences:
			case PdbCustomDebugInfoKind.CompilationOptions:
			case PdbCustomDebugInfoKind.TypeDefinitionDocuments:
			case PdbCustomDebugInfoKind.EditAndContinueStateMachineStateMap:
			case PdbCustomDebugInfoKind.PrimaryConstructorInformationBlob:
				AddCustomDebugInformationCore(serializerMethodContext, encodedToken, cdi, cdi.Guid);
				break;

			case PdbCustomDebugInfoKind.AsyncMethod:
				// This is a portable PDB pseudo CDI
				AddCustomDebugInformationCore(serializerMethodContext, encodedToken, cdi, CustomDebugInfoGuids.AsyncMethodSteppingInformationBlob);
				AddStateMachineMethod(cdi, token, ((PdbAsyncMethodCustomDebugInfo)cdi).KickoffMethod);
				break;

			case PdbCustomDebugInfoKind.IteratorMethod:
				// This is a portable PDB pseudo CDI
				AddStateMachineMethod(cdi, token, ((PdbIteratorMethodCustomDebugInfo)cdi).KickoffMethod);
				break;

			case PdbCustomDebugInfoKind.StateMachineTypeName:
				// A Windows PDB has the state machine type of a kickoff method (an iterator or async method), a portable
				// PDB has the kickoff method of the state machine's MoveNext method (StateMachineMethod table)
				AddStateMachineMethod((PdbStateMachineTypeNameCustomDebugInfo)cdi, token);
				break;

			default:
				Error("Unknown custom debug info {0}.", cdi.Kind);
				break;
			}
		}

		void AddStateMachineMethod(PdbCustomDebugInfo cdi, uint moveNextMethodToken, MethodDef? kickoffMethod) {
			Debug2.Assert(new MDToken(moveNextMethodToken).Table == Table.Method);
			Debug2.Assert(debugMetadata is not null);
			if (kickoffMethod is null) {
				Error("KickoffMethod is null");
				return;
			}
			var row = new RawStateMachineMethodRow(new MDToken(moveNextMethodToken).Rid, GetRid(kickoffMethod));
			debugMetadata.stateMachineMethodInfos.Add(cdi, row);
		}

		void AddStateMachineMethod(PdbStateMachineTypeNameCustomDebugInfo cdi, uint kickoffMethodToken) {
			Debug2.Assert(debugMetadata is not null);
			var moveNext = cdi.Type?.FindMethod("MoveNext");
			if (moveNext is null)
				return;
			// An async MoveNext method's row is added by its async method info. Don't add a second row.
			if (moveNext.HasCustomDebugInfos) {
				foreach (var moveNextCdi in moveNext.CustomDebugInfos) {
					if (moveNextCdi?.Kind is PdbCustomDebugInfoKind.AsyncMethod or PdbCustomDebugInfoKind.IteratorMethod)
						return;
				}
			}
			uint moveNextRid = GetRid(moveNext);
			if (moveNextRid == 0)
				return;
			var row = new RawStateMachineMethodRow(moveNextRid, new MDToken(kickoffMethodToken).Rid);
			debugMetadata.stateMachineMethodInfos.Add(cdi, row);
		}

		void AddCustomDebugInformationCore(SerializerMethodContext serializerMethodContext, uint encodedToken, PdbCustomDebugInfo cdi, Guid cdiGuid) {
			Debug2.Assert(debugMetadata is not null);

			if (cdi is PdbTypeDefinitionDocumentsDebugInfo typeDocuments) {
				// A type's custom debug info is written before the method bodies, whose sequence points add
				// the documents that aren't in PdbState.Documents: add them here or they have no rid
				var documents = typeDocuments.Documents;
				for (int i = 0; i < documents.Count; i++) {
					if (documents[i] is PdbDocument document)
						AddPdbDocument(document);
				}
			}

			// It was created from the locals of a VB Windows PDB, which can always be written, so it isn't an error if the user changed
			// the body and didn't update it
			if (cdi is PdbStateMachineHoistedLocalScopesCustomDebugInfo { VisualBasicLocals: not null } hoistedScopes && !serializerMethodContext.IsValid(hoistedScopes)) {
				Warning("The hoisted local scopes aren't written, maybe an instruction was removed from the body");
				return;
			}

			var bwctx = AllocBinaryWriterContext();
			var cdiBlob = PortablePdbCustomDebugInfoWriter.Write(this, serializerMethodContext, this, cdi, bwctx);
			Debug2.AssertInput(cdiGuid != Guid.Empty);
			Free(ref bwctx);
			var row = new RawCustomDebugInformationRow(encodedToken,
						debugMetadata.guidHeap.Add(cdiGuid),
						debugMetadata.blobHeap.Add(cdiBlob));
			debugMetadata.customDebugInfos.Add(cdi, row);
		}

		void InitializeMethodDebugInformation() {
			if (debugMetadata is null)
				return;
			// All rows, also the rows of deleted methods and the dummy methods that PreserveTokensMetadata adds
			int numMethods = tablesHeap.MethodTable.Rows;
			for (int i = 0; i < numMethods; i++)
				debugMetadata.tablesHeap.MethodDebugInformationTable.Create(new RawMethodDebugInformationRow());
		}

		void AddPdbDocuments() {
			if (debugMetadata is null)
				return;
			foreach (var doc in module.PdbState!.Documents)
				AddPdbDocument(doc);
		}

		uint AddPdbDocument(PdbDocument? doc) {
			Debug2.Assert(debugMetadata is not null);
			if (doc is null) {
				Error("PdbDocument is null");
				return 0;
			}
			if (debugMetadata.pdbDocumentInfos.TryGetRid(doc, out uint rid))
				return rid;
			// Like Roslyn, a missing GUID is index 0 (the reader returns Guid.Empty) instead of an all-zero GUID
			var row = new RawDocumentRow(GetDocumentNameBlobOffset(doc.Url),
							AddDebugGuid(doc.CheckSumAlgorithmId),
							debugMetadata.blobHeap.Add(doc.CheckSum),
							AddDebugGuid(doc.Language));
			rid = debugMetadata.tablesHeap.DocumentTable.Add(row);
			debugMetadata.pdbDocumentInfos.Add(doc, rid);
			AddCustomDebugInformationList(Table.Document, rid, doc.CustomDebugInfos);
			return rid;
		}

		uint AddDebugGuid(Guid guid) => guid == Guid.Empty ? 0 : debugMetadata!.guidHeap.Add(guid);

		uint GetDocumentNameBlobOffset(string? name) {
			Debug2.Assert(debugMetadata is not null);
			if (name is null) {
				Error("Document name is null");
				name = string.Empty;
			}

			var bwctx = AllocBinaryWriterContext();
			var outStream = bwctx.OutStream;
			var writer = bwctx.Writer;
			outStream.SetLength(0);
			outStream.Position = 0;
			// Same separator as System.Reflection.Metadata's MetadataBuilder.GetOrAddDocumentName
			// so the output doesn't depend on the OS
			char separator = ChooseDocumentNameSeparator(name);
			var parts = name.Split(separator);
			writer.WriteByte((byte)separator);
			for (int i = 0; i < parts.Length; i++) {
				var part = parts[i];
				uint partOffset = debugMetadata.blobHeap.Add(WriterUtils.GetUTF8BytesKeepUnpairedSurrogates(part));
				writer.WriteCompressedUInt32(partOffset);
			}

			var res = debugMetadata.blobHeap.Add(outStream.ToArray());
			Free(ref bwctx);
			return res;
		}

		static char ChooseDocumentNameSeparator(string name) {
			int slashes = 0, backslashes = 0;
			foreach (var c in name) {
				if (c == '/')
					slashes++;
				else if (c == '\\')
					backslashes++;
			}
			return slashes >= backslashes ? '/' : '\\';
		}

		uint AddImportScope(PdbImportScope? scope) {
			Debug2.Assert(debugMetadata is not null);
			if (scope is null)
				return 0;
			if (debugMetadata.importScopeInfos.TryGetRid(scope, out uint rid)) {
				if (rid == 0)
					Error("PdbImportScope has an infinite Parent loop");
				return rid;
			}

			// The Parent chain can be long, so don't recurse. Blobs and rows are added in the same
			// order as the old recursive code: first each scope's imports, from this scope up to the
			// first parent that's already been added, then the rows, from the top down to this scope.
			var chain = new List<PdbImportScope>();
			var chainImports = new List<byte[]>();
			var bwctx = AllocBinaryWriterContext();
			var outStream = bwctx.OutStream;
			var writer = bwctx.Writer;
			uint parentRid = 0;
			for (var current = scope; ;) {
				debugMetadata.importScopeInfos.Add(current, 0);   // rid 0 = being added, so a loop is found
				outStream.SetLength(0);
				outStream.Position = 0;
				ImportScopeBlobWriter.Write(this, this, writer, debugMetadata.blobHeap, current.Imports);
				chain.Add(current);
				chainImports.Add(outStream.ToArray());

				current = current.Parent;
				if (current is null)
					break;
				if (debugMetadata.importScopeInfos.TryGetRid(current, out parentRid)) {
					if (parentRid == 0)
						Error("PdbImportScope has an infinite Parent loop");
					break;
				}
			}
			Free(ref bwctx);

			for (int i = chain.Count - 1; i >= 0; i--) {
				var current = chain[i];
				var row = new RawImportScopeRow(parentRid, debugMetadata.blobHeap.Add(chainImports[i]));
				rid = debugMetadata.tablesHeap.ImportScopeTable.Add(row);
				debugMetadata.importScopeInfos.SetRid(current, rid);
				AddCustomDebugInformationList(Table.ImportScope, rid, current.CustomDebugInfos);
				parentRid = rid;
			}
			return parentRid;
		}

		void AddLocalVariable(PdbLocal? local, CilBody? body) {
			Debug2.Assert(debugMetadata is not null);
			if (local is null) {
				Error("PDB local is null");
				return;
			}
			if (!PdbUtils.IsValidLocal(local, body, out var errorMessage)) {
				Error(errorMessage, local.Name);
				return;
			}
			// It's not possible to write the index, it would be another local. It has been reported that the method has too many locals.
			if (local.Index > ushort.MaxValue)
				return;
			if ((uint)local.Attributes > ushort.MaxValue)
				Warning("PDB local '{0}' has attributes with more than 16 bits: 0x{1:X}", local.Name, (uint)local.Attributes);
			var row = new RawLocalVariableRow(unchecked((ushort)local.Attributes), (ushort)local.Index, debugMetadata.stringsHeap.Add(local.Name));
			uint rid = debugMetadata.tablesHeap.LocalVariableTable.Create(row);
			// It can be written more than once, eg. if two methods have the same body
			debugMetadata.localVariableInfos.SetRid(local, rid);
			AddCustomDebugInformationList(Table.LocalVariable, rid, local.CustomDebugInfos);
		}

		TypeSig? GetLocalConstantTypeFromValue(object? value) {
			var corLibTypes = module.CorLibTypes;
			return value switch {
				// A Windows PDB stores "" as null and null as 0, so without a type it could've been
				// "" or any null reference. OBJECT + null value is a valid null reference constant.
				null => corLibTypes.Object,
				bool => corLibTypes.Boolean,
				char => corLibTypes.Char,
				sbyte => corLibTypes.SByte,
				byte => corLibTypes.Byte,
				short => corLibTypes.Int16,
				ushort => corLibTypes.UInt16,
				int => corLibTypes.Int32,
				uint => corLibTypes.UInt32,
				long => corLibTypes.Int64,
				ulong => corLibTypes.UInt64,
				float => corLibTypes.Single,
				double => corLibTypes.Double,
				string => corLibTypes.String,
				decimal => new ValueTypeSig(corLibTypes.GetTypeRef("System", "Decimal")),
				DateTime => new ValueTypeSig(corLibTypes.GetTypeRef("System", "DateTime")),
				_ => null,
			};
		}

		Action<string> CreateConstantWarning(PdbConstant constant) => message => Warning("PDB constant '{0}': {1}", constant.Name, message);

		void AddLocalConstant(PdbConstant constant) {
			Debug2.Assert(debugMetadata is not null);
			if (constant is null) {
				Error("PDB constant is null");
				return;
			}

			// A constant read from a Windows PDB has no type if its signature token is 0 (eg. Pdb2Pdb). The
			// portable PDB blob must have a type so use the value's type.
			var type = constant.Type ?? GetLocalConstantTypeFromValue(constant.Value);
			if (type is null) {
				Error("PDB constant {0} has no type and its type can't be determined from its value", constant.Name);
				return;
			}

			var bwctx = AllocBinaryWriterContext();
			var outStream = bwctx.OutStream;
			var writer = bwctx.Writer;
			outStream.SetLength(0);
			outStream.Position = 0;
			// Nothing is reported if it was read from a file and wasn't changed
			LocalConstantSigBlobWriter.Write(this, this, writer, type, constant.Value,
				constant.IsOriginal ? null : CreateConstantWarning(constant));
			var signature = outStream.ToArray();
			Free(ref bwctx);

			var row = new RawLocalConstantRow(debugMetadata.stringsHeap.Add(constant.Name), debugMetadata.blobHeap.Add(signature));
			uint rid = debugMetadata.tablesHeap.LocalConstantTable.Create(row);
			// It can be written more than once, eg. if two methods have the same body
			debugMetadata.localConstantInfos.SetRid(constant, rid);
			AddCustomDebugInformationList(Table.LocalConstant, rid, constant.CustomDebugInfos);
		}

		/// <summary>
		/// Writes the portable PDB to <paramref name="output"/>.
		/// </summary>
		/// <param name="output">Output stream</param>
		/// <param name="entryPointToken">Entry point token</param>
		/// <param name="pdbIdOffset">Updated with the offset of the 20-byte PDB ID. The caller is responsible for initializing it with the PDB ID</param>
		internal void WritePortablePdb(Stream output, uint entryPointToken, out long pdbIdOffset) {
			if (debugMetadata is null)
				throw new InvalidOperationException();
			var pdbHeap = debugMetadata.PdbHeap;
			pdbHeap.EntryPoint = entryPointToken;

			tablesHeap.GetSystemTableRows(out ulong systemTablesMask, pdbHeap.TypeSystemTableRows);
			debugMetadata.tablesHeap.SetSystemTableRows(pdbHeap.TypeSystemTableRows);
			pdbHeap.ReferencedTypeSystemTables = systemTablesMask;
			var writer = new DataWriter(output);
			debugMetadata.OnBeforeSetOffset();
			debugMetadata.SetOffset(0, 0);
			uint pdbLength = debugMetadata.GetFileLength();
			// Don't let a MemoryStream grow by doubling its buffer: a big PDB (eg. with embedded
			// source files) would allocate about 2x its size more than needed.
			if (output is MemoryStream memStream) {
				long neededCapacity = memStream.Position + pdbLength;
				// A bigger PDB fails when it's written
				if (memStream.Capacity < neededCapacity && neededCapacity <= MaxByteArrayLength)
					memStream.Capacity = (int)neededCapacity;
			}
			debugMetadata.VerifyWriteTo(writer);
			pdbIdOffset = (long)pdbHeap.PdbIdOffset;
		}

		/// <inheritdoc/>
		uint ISignatureWriterHelper.ToEncodedToken(ITypeDefOrRef typeDefOrRef) => AddTypeDefOrRef(typeDefOrRef);

		/// <inheritdoc/>
		void IWriterError.Error(string message) => Error(message);

		internal void WarningFromMethodBodyWriter(string message) => Warning(message);

		/// <inheritdoc/>
		void IWriterError2.Error(string message, params object?[] args) => Error(message, args);

		void IWriterWarning.Warning(string message, params object?[] args) => Warning(message, args);

		/// <inheritdoc/>
		bool IFullNameFactoryHelper.MustUseAssemblyName(IType? type) =>
			FullNameFactory.MustUseAssemblyName(module, type, OptimizeCustomAttributeSerializedTypeNames);

		/// <summary>
		/// Called before any other methods
		/// </summary>
		protected virtual void Initialize() {
		}

		/// <summary>
		/// Gets all <see cref="TypeDef"/>s that should be saved in the meta data
		/// </summary>
		protected abstract TypeDef[] GetAllTypeDefs();

		/// <summary>
		/// Initializes <c>TypeDef</c> rids and creates raw rows, but does not initialize
		/// any columns.
		/// </summary>
		protected abstract void AllocateTypeDefRids();

		/// <summary>
		/// Allocates <c>Field</c>, <c>Method</c>, <c>Property</c>, <c>Event</c>, <c>Param</c>:
		/// rid and raw row, but doesn't initialize the raw row.
		/// Initializes <c>TypeDef</c> columns: <c>FieldList</c>, <c>MethodList</c>.
		/// Initializes <c>Method</c> column: <c>ParamList</c>.
		/// Initializes <see cref="Metadata.eventMapInfos"/> and <see cref="Metadata.propertyMapInfos"/>.
		/// </summary>
		protected abstract void AllocateMemberDefRids();

		/// <summary>
		/// Adds a <see cref="TypeRef"/>. Its custom attributes are also added.
		/// </summary>
		/// <param name="tr">Type reference</param>
		/// <returns>Its new rid</returns>
		protected abstract uint AddTypeRef(TypeRef? tr);

		/// <summary>
		/// Adds a <see cref="TypeSpec"/>. Its custom attributes are also added.
		/// </summary>
		/// <param name="ts">Type spec</param>
		/// <returns>Its new rid</returns>
		protected abstract uint AddTypeSpec(TypeSpec? ts);

		/// <summary>
		/// Adds a <see cref="MemberRef"/>. Its custom attributes are also added.
		/// </summary>
		/// <param name="mr">Member ref</param>
		/// <returns>Its new rid</returns>
		protected abstract uint AddMemberRef(MemberRef? mr);

		/// <summary>
		/// Adds a <see cref="StandAloneSig"/>. Its custom attributes are also added.
		/// </summary>
		/// <param name="sas">Stand alone sig</param>
		/// <returns>Its new rid</returns>
		protected abstract uint AddStandAloneSig(StandAloneSig? sas);

		/// <summary>
		/// Adds a <see cref="MethodSpec"/>. Its custom attributes are also added.
		/// </summary>
		/// <param name="ms">Method spec</param>
		/// <returns>Its new rid</returns>
		protected abstract uint AddMethodSpec(MethodSpec? ms);

		/// <summary>
		/// Called before sorting the <c>CustomAttribute</c> table. This is the last time anything
		/// can be inserted into this table.
		/// </summary>
		protected virtual void BeforeSortingCustomAttributes() {
		}

		/// <summary>
		/// Called after everything has been initialized. The sub class can initialize more
		/// rows if necessary or do nothing. After this method has been called, nothing else
		/// can be added.
		/// </summary>
		protected virtual void EverythingInitialized() {
		}

		const uint HEAP_ALIGNMENT = 4;

		bool IReuseChunk.CanReuse(RVA origRva, uint origSize) {
			// The caller should've called SetOffset() so we know our final size
			Debug2.Assert(length != 0);
			if (length == 0)
				throw new InvalidOperationException();
			return length <= origSize;
		}

		/// <summary>
		/// Should be called before all chunks get an RVA
		/// </summary>
		internal void OnBeforeSetOffset() =>
			stringsHeap.AddOptimizedStringsAndSetReadOnly();

		/// <inheritdoc/>
		public void SetOffset(FileOffset offset, RVA rva) {
			// This method can be called twice by NativeModuleWriter. It needs to know the size
			// of the final metadata. If it fits in the old location, the new MD will be written
			// there (smaller file size). If the new MD doesn't fit in the old location, this
			// method gets called a second time with the updated offset + rva.
			bool initAll = FileOffset == 0;
			FileOffset = offset;
			RVA = rva;

			if (initAll) {
				// #Strings heap is initialized in OnBeforeSetOffset()
				blobHeap.SetReadOnly();
				guidHeap.SetReadOnly();
				tablesHeap.SetReadOnly();
				pdbHeap.SetReadOnly();
				tablesHeap.BigStrings = stringsHeap.IsBig;
				tablesHeap.BigBlob = blobHeap.IsBig;
				tablesHeap.BigGuid = guidHeap.IsBig;
				metadataHeader.Heaps = GetHeaps();
			}

			metadataHeader.SetOffset(offset, rva);
			uint len = metadataHeader.GetFileLength();
			offset = OffsetUtils.Add(offset, len);
			rva = OffsetUtils.Add(rva, len);

			foreach (var heap in metadataHeader.Heaps) {
				// Same padding as WriteTo(). The file offset can't be aligned on its own: if it isn't aligned like the
				// RVA (eg. FileAlignment is 1), the offsets in the metadata header wouldn't be where the heaps are.
				uint padding = (uint)OffsetUtils.AlignUp(rva, HEAP_ALIGNMENT) - (uint)rva;
				offset = OffsetUtils.Add(offset, padding);
				rva = OffsetUtils.Add(rva, padding);
				heap.SetOffset(offset, rva);
				len = heap.GetFileLength();
				offset = OffsetUtils.Add(offset, len);
				rva = OffsetUtils.Add(rva, len);
			}
			// The CLR rejects a heap whose offset is the size of the metadata
			if (!isStandaloneDebugMetadata && HasEmptyLastHeap) {
				offset = OffsetUtils.Add(offset, HEAP_ALIGNMENT);
				rva = OffsetUtils.Add(rva, HEAP_ALIGNMENT);
			}
			Debug2.Assert(initAll || length == rva - RVA);
			if (!(initAll || length == rva - RVA))
				throw new InvalidOperationException();
			length = rva - RVA;

			if (!isStandaloneDebugMetadata && initAll)
				UpdateMethodAndFieldRvas();
		}

		bool HasEmptyLastHeap => metadataHeader.Heaps is { Count: > 0 } heaps && heaps[heaps.Count - 1].GetFileLength() == 0;

		internal void UpdateMethodAndFieldRvas() {
			UpdateMethodRvas();
			UpdateFieldRvas();
		}

		List<IHeap> GetHeaps() {
			var heaps = new List<IHeap>();

			if (isStandaloneDebugMetadata) {
				heaps.Add(pdbHeap);
				heaps.Add(tablesHeap);
				var debugFlags = options.DebugFlags;
				if (!stringsHeap.IsEmpty || (debugFlags & MetadataFlags.AlwaysCreateStringsHeap) != 0)
					heaps.Add(stringsHeap);
				if (!usHeap.IsEmpty || (debugFlags & MetadataFlags.AlwaysCreateUSHeap) != 0)
					heaps.Add(usHeap);
				if (!guidHeap.IsEmpty || (debugFlags & MetadataFlags.AlwaysCreateGuidHeap) != 0)
					heaps.Add(guidHeap);
				if (!blobHeap.IsEmpty || (debugFlags & MetadataFlags.AlwaysCreateBlobHeap) != 0)
					heaps.Add(blobHeap);
			}
			else {
				heaps.Add(tablesHeap);
				if (!stringsHeap.IsEmpty || AlwaysCreateStringsHeap)
					heaps.Add(stringsHeap);
				if (!usHeap.IsEmpty || AlwaysCreateUSHeap)
					heaps.Add(usHeap);
				if (!guidHeap.IsEmpty || AlwaysCreateGuidHeap)
					heaps.Add(guidHeap);
				if (!blobHeap.IsEmpty || AlwaysCreateBlobHeap)
					heaps.Add(blobHeap);

				if (tablesHeap.IsENC)
					AddCustomHeapsToENCMetadata(heaps);
				else
					heaps.AddRange(options.CustomHeaps);
				options.RaiseMetadataHeapsAdded(new MetadataHeapsAddedEventArgs(this, heaps));
				if (heaps.Count > ushort.MaxValue) {
					Error("There are too many metadata heaps: {0}. The max is {1}, the last custom heaps aren't written.", heaps.Count, ushort.MaxValue);
					for (int i = heaps.Count - 1; i >= 0 && heaps.Count > ushort.MaxValue; i--) {
						var heap = heaps[i];
						if (heap != tablesHeap && heap != stringsHeap && heap != usHeap && heap != guidHeap && heap != blobHeap)
							heaps.RemoveAt(i);
					}
				}
				// Our heaps have valid names, but the user's heaps and the custom streams of a file may not
				foreach (var heap in heaps) {
					var name = heap.Name;
					MetadataHeader.GetHeapNameBytes(name, out bool isValid);
					if (!isValid)
						Error("Metadata heap name '{0}' has more than {1} bytes or a char > 0xFF. It's truncated and chars > 0xFF are written as '?'.", name, MetadataHeader.MaxHeapNameLength - 1);
					// The CLR doesn't load such a file. If the original file has the heap, the new file isn't worse.
					else if (String2.IsNullOrEmpty(name) && heap is not DataReaderHeap { OptionalOriginalStream: not null })
						Error("A metadata heap has an empty name");
					else if (name is not null && name.IndexOf('\0') >= 0)
						Warning("Metadata heap name '{0}' has a NUL. The rest of the name can't be read.", name.Replace("\0", "\\0"));
				}
			}

			return heaps;
		}

		// The runtime uses the first heap with a known name if the tables heap is #- (and the last one if it's #~), it also
		// accepts lower case names, and it reads all columns as 4 bytes if there's a #JTD heap. The unused heaps of a file with a
		// #~ heap (see MetadataOptions.PreserveHeapOrder()) would be used instead of our heaps.
		void AddCustomHeapsToENCMetadata(List<IHeap> heaps) {
			foreach (var heap in options.CustomHeaps) {
				if (heap is DataReaderHeap { OptionalOriginalStream: not null } && IsUsedInENCMetadata(heap.Name))
					Warning("The metadata heap '{0}' of the original file isn't written. It wasn't used, but it would be used in the new file since the tables heap is #-.", heap.Name);
				else
					heaps.Add(heap);
			}
		}

		bool IsUsedInENCMetadata(string name) =>
			name.ToUpperInvariant() switch {
				"#~" or "#-" or "#SCHEMA" or "#STRINGS" or "#US" or "#BLOB" or "#GUID" => true,
				// The user could've set the option because the file has this heap
				"#JTD" => !(options.TablesHeapOptions.ForceBigColumns ?? false),
				_ => false,
			};

		/// <inheritdoc/>
		public uint GetFileLength() => length;

		/// <inheritdoc/>
		public uint GetVirtualSize() => GetFileLength();

		/// <inheritdoc/>
		public uint CalculateAlignment() => 0;

		/// <inheritdoc/>
		public void WriteTo(DataWriter writer) {
			var rva2 = RVA;
			metadataHeader.VerifyWriteTo(writer);
			rva2 += metadataHeader.GetFileLength();

			foreach (var heap in metadataHeader.Heaps) {
				writer.WriteZeros((int)(rva2.AlignUp(HEAP_ALIGNMENT) - rva2));
				rva2 = rva2.AlignUp(HEAP_ALIGNMENT);
				heap.VerifyWriteTo(writer);
				rva2 += heap.GetFileLength();
			}
			if (!isStandaloneDebugMetadata && HasEmptyLastHeap)
				writer.WriteZeros((int)HEAP_ALIGNMENT);
		}

		// HasCustomDebugInfos creates the (empty) list of every type, field, param, etc. Don't call it
		// if no portable PDB is written: nothing would be done with the list.
		bool HasDebugMetadata => debugMetadata is not null;

		/// <summary>
		/// Gets the <see cref="ParamDef"/>s sorted by sequence, same order as <see cref="Sort(IEnumerable{ParamDef})"/>.
		/// Nothing is allocated: the returned list is reused by the next call.
		/// </summary>
		/// <param name="pds">All <see cref="ParamDef"/>s</param>
		/// <returns>A sorted <see cref="ParamDef"/> list, only valid until the next call</returns>
		internal List<ParamDef> GetSortedParamDefs(IList<ParamDef> pds) {
			var sorted = sortedParamDefs;
			sorted.Clear();
			int count = pds.Count;
			for (int i = 0; i < count; i++) {
				var pd = pds[i];
				int sequence = pd is null ? -1 : pd.Sequence;
				// A stable insertion sort. Almost all lists are already sorted and have a few elements
				int j = sorted.Count;
				while (j > 0 && (sorted[j - 1] is ParamDef other ? other.Sequence : -1) > sequence)
					j--;
				// The callers ignore null elements (the list of a method can't have any)
				sorted.Insert(j, pd!);
			}
			return sorted;
		}
		readonly List<ParamDef> sortedParamDefs = [];

		/// <summary>
		/// Sorts the <see cref="ParamDef"/>s
		/// </summary>
		/// <param name="pds">All <see cref="ParamDef"/>s</param>
		/// <returns>A sorted <see cref="ParamDef"/> list</returns>
		protected static List<ParamDef> Sort(IEnumerable<ParamDef> pds) {
			// A stable sort (List<T>.Sort() isn't): params with the same sequence (invalid metadata) must keep
			// their order or they'd be written in another order every time the module is written.
			return [.. pds.OrderBy(a => a is null ? -1 : a.Sequence)];
		}

		DataWriterContext AllocBinaryWriterContext() {
			if (binaryWriterContexts.Count == 0)
				return new DataWriterContext();
			var res = binaryWriterContexts[binaryWriterContexts.Count - 1];
			binaryWriterContexts.RemoveAt(binaryWriterContexts.Count - 1);
			return res;
		}

		void Free(ref DataWriterContext ctx) {
			binaryWriterContexts.Add(ctx);
			ctx = null!;
		}

		SerializerMethodContext AllocSerializerMethodContext() {
			if (serializerMethodContexts.Count == 0)
				return new SerializerMethodContext(this);
			var res = serializerMethodContexts[serializerMethodContexts.Count - 1];
			serializerMethodContexts.RemoveAt(serializerMethodContexts.Count - 1);
			return res;
		}

		void Free(ref SerializerMethodContext ctx) {
			serializerMethodContexts.Add(ctx);
			ctx = null!;
		}
	}
}
