// dnlib: See LICENSE.txt for more info

namespace dnlib.DotNet.MD {
#pragma warning disable 1591 // Missing XML comment for publicly visible type or member
	/// <summary>
	/// Raw contents of an uncompressed Module table row
	/// </summary>
	public readonly struct RawModuleRow(ushort Generation, uint Name, uint Mvid, uint EncId, uint EncBaseId) {
		public readonly ushort Generation = Generation;
		public readonly uint Name = Name;
		public readonly uint Mvid = Mvid;
		public readonly uint EncId = EncId;
		public readonly uint EncBaseId = EncBaseId;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Generation,
				1 => Name,
				2 => Mvid,
				3 => EncId,
				4 => EncBaseId,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed TypeRef table row
	/// </summary>
	public readonly struct RawTypeRefRow(uint ResolutionScope, uint Name, uint Namespace) {
		public readonly uint ResolutionScope = ResolutionScope;
		public readonly uint Name = Name;
		public readonly uint Namespace = Namespace;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => ResolutionScope,
				1 => Name,
				2 => Namespace,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed TypeDef table row
	/// </summary>
	public readonly struct RawTypeDefRow(uint Flags, uint Name, uint Namespace, uint Extends, uint FieldList, uint MethodList) {
		public readonly uint Flags = Flags;
		public readonly uint Name = Name;
		public readonly uint Namespace = Namespace;
		public readonly uint Extends = Extends;
		public readonly uint FieldList = FieldList;
		public readonly uint MethodList = MethodList;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Flags,
				1 => Name,
				2 => Namespace,
				3 => Extends,
				4 => FieldList,
				5 => MethodList,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed FieldPtr table row
	/// </summary>
	public readonly struct RawFieldPtrRow(uint Field) {
		public readonly uint Field = Field;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Field,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed Field table row
	/// </summary>
	public readonly struct RawFieldRow(ushort Flags, uint Name, uint Signature) {
		public readonly ushort Flags = Flags;
		public readonly uint Name = Name;
		public readonly uint Signature = Signature;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Flags,
				1 => Name,
				2 => Signature,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed MethodPtr table row
	/// </summary>
	public readonly struct RawMethodPtrRow(uint Method) {
		public readonly uint Method = Method;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Method,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed Method table row
	/// </summary>
	public readonly struct RawMethodRow(uint RVA, ushort ImplFlags, ushort Flags, uint Name, uint Signature, uint ParamList) {
		public readonly uint RVA = RVA;
		public readonly ushort ImplFlags = ImplFlags;
		public readonly ushort Flags = Flags;
		public readonly uint Name = Name;
		public readonly uint Signature = Signature;
		public readonly uint ParamList = ParamList;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => RVA,
				1 => ImplFlags,
				2 => Flags,
				3 => Name,
				4 => Signature,
				5 => ParamList,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed ParamPtr table row
	/// </summary>
	public readonly struct RawParamPtrRow(uint Param) {
		public readonly uint Param = Param;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Param,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed Param table row
	/// </summary>
	public readonly struct RawParamRow(ushort Flags, ushort Sequence, uint Name) {
		public readonly ushort Flags = Flags;
		public readonly ushort Sequence = Sequence;
		public readonly uint Name = Name;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Flags,
				1 => Sequence,
				2 => Name,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed InterfaceImpl table row
	/// </summary>
	public readonly struct RawInterfaceImplRow(uint Class, uint Interface) {
		public readonly uint Class = Class;
		public readonly uint Interface = Interface;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Class,
				1 => Interface,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed MemberRef table row
	/// </summary>
	public readonly struct RawMemberRefRow(uint Class, uint Name, uint Signature) {
		public readonly uint Class = Class;
		public readonly uint Name = Name;
		public readonly uint Signature = Signature;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Class,
				1 => Name,
				2 => Signature,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed Constant table row
	/// </summary>
	public readonly struct RawConstantRow(byte Type, byte Padding, uint Parent, uint Value) {
		public readonly byte Type = Type;
		public readonly byte Padding = Padding;
		public readonly uint Parent = Parent;
		public readonly uint Value = Value;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Type,
				1 => Padding,
				2 => Parent,
				3 => Value,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed CustomAttribute table row
	/// </summary>
	public readonly struct RawCustomAttributeRow(uint Parent, uint Type, uint Value) {
		public readonly uint Parent = Parent;
		public readonly uint Type = Type;
		public readonly uint Value = Value;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Parent,
				1 => Type,
				2 => Value,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed FieldMarshal table row
	/// </summary>
	public readonly struct RawFieldMarshalRow(uint Parent, uint NativeType) {
		public readonly uint Parent = Parent;
		public readonly uint NativeType = NativeType;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Parent,
				1 => NativeType,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed DeclSecurity table row
	/// </summary>
	public readonly struct RawDeclSecurityRow(short Action, uint Parent, uint PermissionSet) {
		public readonly short Action = Action;
		public readonly uint Parent = Parent;
		public readonly uint PermissionSet = PermissionSet;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				// The column is 2 bytes: not sign extended, like TablesStream.TryReadColumn()
				0 => unchecked((ushort)Action),
				1 => Parent,
				2 => PermissionSet,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed ClassLayout table row
	/// </summary>
	public readonly struct RawClassLayoutRow(ushort PackingSize, uint ClassSize, uint Parent) {
		public readonly ushort PackingSize = PackingSize;
		public readonly uint ClassSize = ClassSize;
		public readonly uint Parent = Parent;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => PackingSize,
				1 => ClassSize,
				2 => Parent,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed FieldLayout table row
	/// </summary>
	public readonly struct RawFieldLayoutRow(uint OffSet, uint Field) {
		public readonly uint OffSet = OffSet;
		public readonly uint Field = Field;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => OffSet,
				1 => Field,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed StandAloneSig table row
	/// </summary>
	public readonly struct RawStandAloneSigRow(uint Signature) {
		public readonly uint Signature = Signature;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Signature,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed EventMap table row
	/// </summary>
	public readonly struct RawEventMapRow(uint Parent, uint EventList) {
		public readonly uint Parent = Parent;
		public readonly uint EventList = EventList;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Parent,
				1 => EventList,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed EventPtr table row
	/// </summary>
	public readonly struct RawEventPtrRow(uint Event) {
		public readonly uint Event = Event;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Event,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed Event table row
	/// </summary>
	public readonly struct RawEventRow(ushort EventFlags, uint Name, uint EventType) {
		public readonly ushort EventFlags = EventFlags;
		public readonly uint Name = Name;
		public readonly uint EventType = EventType;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => EventFlags,
				1 => Name,
				2 => EventType,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed PropertyMap table row
	/// </summary>
	public readonly struct RawPropertyMapRow(uint Parent, uint PropertyList) {
		public readonly uint Parent = Parent;
		public readonly uint PropertyList = PropertyList;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Parent,
				1 => PropertyList,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed PropertyPtr table row
	/// </summary>
	public readonly struct RawPropertyPtrRow(uint Property) {
		public readonly uint Property = Property;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Property,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed Property table row
	/// </summary>
	public readonly struct RawPropertyRow(ushort PropFlags, uint Name, uint Type) {
		public readonly ushort PropFlags = PropFlags;
		public readonly uint Name = Name;
		public readonly uint Type = Type;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => PropFlags,
				1 => Name,
				2 => Type,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed MethodSemantics table row
	/// </summary>
	public readonly struct RawMethodSemanticsRow(ushort Semantic, uint Method, uint Association) {
		public readonly ushort Semantic = Semantic;
		public readonly uint Method = Method;
		public readonly uint Association = Association;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Semantic,
				1 => Method,
				2 => Association,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed MethodImpl table row
	/// </summary>
	public readonly struct RawMethodImplRow(uint Class, uint MethodBody, uint MethodDeclaration) {
		public readonly uint Class = Class;
		public readonly uint MethodBody = MethodBody;
		public readonly uint MethodDeclaration = MethodDeclaration;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Class,
				1 => MethodBody,
				2 => MethodDeclaration,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed ModuleRef table row
	/// </summary>
	public readonly struct RawModuleRefRow(uint Name) {
		public readonly uint Name = Name;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Name,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed TypeSpec table row
	/// </summary>
	public readonly struct RawTypeSpecRow(uint Signature) {
		public readonly uint Signature = Signature;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Signature,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed ImplMap table row
	/// </summary>
	public readonly struct RawImplMapRow(ushort MappingFlags, uint MemberForwarded, uint ImportName, uint ImportScope) {
		public readonly ushort MappingFlags = MappingFlags;
		public readonly uint MemberForwarded = MemberForwarded;
		public readonly uint ImportName = ImportName;
		public readonly uint ImportScope = ImportScope;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => MappingFlags,
				1 => MemberForwarded,
				2 => ImportName,
				3 => ImportScope,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed FieldRVA table row
	/// </summary>
	public readonly struct RawFieldRVARow(uint RVA, uint Field) {
		public readonly uint RVA = RVA;
		public readonly uint Field = Field;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => RVA,
				1 => Field,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed ENCLog table row
	/// </summary>
	public readonly struct RawENCLogRow(uint Token, uint FuncCode) {
		public readonly uint Token = Token;
		public readonly uint FuncCode = FuncCode;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Token,
				1 => FuncCode,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed ENCMap table row
	/// </summary>
	public readonly struct RawENCMapRow(uint Token) {
		public readonly uint Token = Token;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Token,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed Assembly table row
	/// </summary>
	public readonly struct RawAssemblyRow(uint HashAlgId, ushort MajorVersion, ushort MinorVersion, ushort BuildNumber, ushort RevisionNumber, uint Flags, uint PublicKey, uint Name, uint Locale) {
		public readonly uint HashAlgId = HashAlgId;
		public readonly ushort MajorVersion = MajorVersion;
		public readonly ushort MinorVersion = MinorVersion;
		public readonly ushort BuildNumber = BuildNumber;
		public readonly ushort RevisionNumber = RevisionNumber;
		public readonly uint Flags = Flags;
		public readonly uint PublicKey = PublicKey;
		public readonly uint Name = Name;
		public readonly uint Locale = Locale;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => HashAlgId,
				1 => MajorVersion,
				2 => MinorVersion,
				3 => BuildNumber,
				4 => RevisionNumber,
				5 => Flags,
				6 => PublicKey,
				7 => Name,
				8 => Locale,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed AssemblyProcessor table row
	/// </summary>
	public readonly struct RawAssemblyProcessorRow(uint Processor) {
		public readonly uint Processor = Processor;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Processor,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed AssemblyOS table row
	/// </summary>
	public readonly struct RawAssemblyOSRow(uint OSPlatformId, uint OSMajorVersion, uint OSMinorVersion) {
		public readonly uint OSPlatformId = OSPlatformId;
		public readonly uint OSMajorVersion = OSMajorVersion;
		public readonly uint OSMinorVersion = OSMinorVersion;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => OSPlatformId,
				1 => OSMajorVersion,
				2 => OSMinorVersion,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed AssemblyRef table row
	/// </summary>
	public readonly struct RawAssemblyRefRow(ushort MajorVersion, ushort MinorVersion, ushort BuildNumber, ushort RevisionNumber, uint Flags, uint PublicKeyOrToken, uint Name, uint Locale, uint HashValue) {
		public readonly ushort MajorVersion = MajorVersion;
		public readonly ushort MinorVersion = MinorVersion;
		public readonly ushort BuildNumber = BuildNumber;
		public readonly ushort RevisionNumber = RevisionNumber;
		public readonly uint Flags = Flags;
		public readonly uint PublicKeyOrToken = PublicKeyOrToken;
		public readonly uint Name = Name;
		public readonly uint Locale = Locale;
		public readonly uint HashValue = HashValue;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => MajorVersion,
				1 => MinorVersion,
				2 => BuildNumber,
				3 => RevisionNumber,
				4 => Flags,
				5 => PublicKeyOrToken,
				6 => Name,
				7 => Locale,
				8 => HashValue,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed AssemblyRefProcessor table row
	/// </summary>
	public readonly struct RawAssemblyRefProcessorRow(uint Processor, uint AssemblyRef) {
		public readonly uint Processor = Processor;
		public readonly uint AssemblyRef = AssemblyRef;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Processor,
				1 => AssemblyRef,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed AssemblyRefOS table row
	/// </summary>
	public readonly struct RawAssemblyRefOSRow(uint OSPlatformId, uint OSMajorVersion, uint OSMinorVersion, uint AssemblyRef) {
		public readonly uint OSPlatformId = OSPlatformId;
		public readonly uint OSMajorVersion = OSMajorVersion;
		public readonly uint OSMinorVersion = OSMinorVersion;
		public readonly uint AssemblyRef = AssemblyRef;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => OSPlatformId,
				1 => OSMajorVersion,
				2 => OSMinorVersion,
				3 => AssemblyRef,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed File table row
	/// </summary>
	public readonly struct RawFileRow(uint Flags, uint Name, uint HashValue) {
		public readonly uint Flags = Flags;
		public readonly uint Name = Name;
		public readonly uint HashValue = HashValue;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Flags,
				1 => Name,
				2 => HashValue,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed ExportedType table row
	/// </summary>
	public readonly struct RawExportedTypeRow(uint Flags, uint TypeDefId, uint TypeName, uint TypeNamespace, uint Implementation) {
		public readonly uint Flags = Flags;
		public readonly uint TypeDefId = TypeDefId;
		public readonly uint TypeName = TypeName;
		public readonly uint TypeNamespace = TypeNamespace;
		public readonly uint Implementation = Implementation;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Flags,
				1 => TypeDefId,
				2 => TypeName,
				3 => TypeNamespace,
				4 => Implementation,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed ManifestResource table row
	/// </summary>
	public readonly struct RawManifestResourceRow(uint Offset, uint Flags, uint Name, uint Implementation) {
		public readonly uint Offset = Offset;
		public readonly uint Flags = Flags;
		public readonly uint Name = Name;
		public readonly uint Implementation = Implementation;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Offset,
				1 => Flags,
				2 => Name,
				3 => Implementation,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed NestedClass table row
	/// </summary>
	public readonly struct RawNestedClassRow(uint NestedClass, uint EnclosingClass) {
		public readonly uint NestedClass = NestedClass;
		public readonly uint EnclosingClass = EnclosingClass;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => NestedClass,
				1 => EnclosingClass,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed GenericParam table row
	/// </summary>
	public readonly struct RawGenericParamRow {
		public readonly ushort Number;
		public readonly ushort Flags;
		public readonly uint Owner;
		public readonly uint Name;
		public readonly uint Kind;

		public RawGenericParamRow(ushort Number, ushort Flags, uint Owner, uint Name, uint Kind) {
			this.Number = Number;
			this.Flags = Flags;
			this.Owner = Owner;
			this.Name = Name;
			this.Kind = Kind;
		}

		public RawGenericParamRow(ushort Number, ushort Flags, uint Owner, uint Name) {
			this.Number = Number;
			this.Flags = Flags;
			this.Owner = Owner;
			this.Name = Name;
			Kind = 0;
		}

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Number,
				1 => Flags,
				2 => Owner,
				3 => Name,
				4 => Kind,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed MethodSpec table row
	/// </summary>
	public readonly struct RawMethodSpecRow(uint Method, uint Instantiation) {
		public readonly uint Method = Method;
		public readonly uint Instantiation = Instantiation;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Method,
				1 => Instantiation,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed GenericParamConstraint table row
	/// </summary>
	public readonly struct RawGenericParamConstraintRow(uint Owner, uint Constraint) {
		public readonly uint Owner = Owner;
		public readonly uint Constraint = Constraint;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Owner,
				1 => Constraint,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed Document table row
	/// </summary>
	public readonly struct RawDocumentRow(uint Name, uint HashAlgorithm, uint Hash, uint Language) {
		public readonly uint Name = Name;
		public readonly uint HashAlgorithm = HashAlgorithm;
		public readonly uint Hash = Hash;
		public readonly uint Language = Language;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Name,
				1 => HashAlgorithm,
				2 => Hash,
				3 => Language,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed MethodDebugInformation table row
	/// </summary>
	public readonly struct RawMethodDebugInformationRow(uint Document, uint SequencePoints) {
		public readonly uint Document = Document;
		public readonly uint SequencePoints = SequencePoints;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Document,
				1 => SequencePoints,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed LocalScope table row
	/// </summary>
	public readonly struct RawLocalScopeRow(uint Method, uint ImportScope, uint VariableList, uint ConstantList, uint StartOffset, uint Length) {
		public readonly uint Method = Method;
		public readonly uint ImportScope = ImportScope;
		public readonly uint VariableList = VariableList;
		public readonly uint ConstantList = ConstantList;
		public readonly uint StartOffset = StartOffset;
		public readonly uint Length = Length;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Method,
				1 => ImportScope,
				2 => VariableList,
				3 => ConstantList,
				4 => StartOffset,
				5 => Length,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed LocalVariable table row
	/// </summary>
	public readonly struct RawLocalVariableRow(ushort Attributes, ushort Index, uint Name) {
		public readonly ushort Attributes = Attributes;
		public readonly ushort Index = Index;
		public readonly uint Name = Name;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Attributes,
				1 => Index,
				2 => Name,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed LocalConstant table row
	/// </summary>
	public readonly struct RawLocalConstantRow(uint Name, uint Signature) {
		public readonly uint Name = Name;
		public readonly uint Signature = Signature;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Name,
				1 => Signature,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed ImportScope table row
	/// </summary>
	public readonly struct RawImportScopeRow(uint Parent, uint Imports) {
		public readonly uint Parent = Parent;
		public readonly uint Imports = Imports;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Parent,
				1 => Imports,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed StateMachineMethod table row
	/// </summary>
	public readonly struct RawStateMachineMethodRow(uint MoveNextMethod, uint KickoffMethod) {
		public readonly uint MoveNextMethod = MoveNextMethod;
		public readonly uint KickoffMethod = KickoffMethod;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => MoveNextMethod,
				1 => KickoffMethod,
				_ => 0,
			};
	}

	/// <summary>
	/// Raw contents of an uncompressed CustomDebugInformation table row
	/// </summary>
	public readonly struct RawCustomDebugInformationRow(uint Parent, uint Kind, uint Value) {
		public readonly uint Parent = Parent;
		public readonly uint Kind = Kind;
		public readonly uint Value = Value;

		/// <summary>
		/// Gets a column
		/// </summary>
		/// <param name="index">Index of column</param>
		/// <returns></returns>
		public uint this[int index] =>
			index switch {
				0 => Parent,
				1 => Kind,
				2 => Value,
				_ => 0,
			};
	}
#pragma warning restore 1591 // Missing XML comment for publicly visible type or member
}
