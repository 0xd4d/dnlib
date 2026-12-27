// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using dnlib.DotNet.MD;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// Does not preserve metadata tokens
	/// </summary>
	sealed class NormalMetadata : Metadata {
		readonly Rows<TypeRef> typeRefInfos = new();
		readonly Rows<TypeDef> typeDefInfos = new();
		readonly Rows<FieldDef> fieldDefInfos = new();
		readonly Rows<MethodDef> methodDefInfos = new();
		readonly Rows<ParamDef> paramDefInfos = new();
		readonly Rows<MemberRef> memberRefInfos = new();
		readonly Rows<StandAloneSig> standAloneSigInfos = new();
		readonly Rows<EventDef> eventDefInfos = new();
		readonly Rows<PropertyDef> propertyDefInfos = new();
		readonly Rows<TypeSpec> typeSpecInfos = new();
		readonly Rows<MethodSpec> methodSpecInfos = new();

		protected override int NumberOfMethods => methodDefInfos.Count;

		public NormalMetadata(ModuleDef module, UniqueChunkList<ByteArrayChunk> constants, MethodBodyChunks methodBodies, NetResources netResources, MetadataOptions? options, DebugMetadataKind debugKind, bool isStandaloneDebugMetadata)
			: base(module, constants, methodBodies, netResources, options, debugKind, isStandaloneDebugMetadata) {
		}

		private protected override void ReserveRows(ModuleDefMD readerModule) {
			base.ReserveRows(readerModule);
			var tables = readerModule.TablesStream;
			typeRefInfos.Reserve((int)tables.TypeRefTable.Rows);
			typeDefInfos.Reserve((int)tables.TypeDefTable.Rows);
			fieldDefInfos.Reserve((int)tables.FieldTable.Rows);
			methodDefInfos.Reserve((int)tables.MethodTable.Rows);
			paramDefInfos.Reserve((int)tables.ParamTable.Rows);
			memberRefInfos.Reserve((int)tables.MemberRefTable.Rows);
			standAloneSigInfos.Reserve((int)tables.StandAloneSigTable.Rows);
			eventDefInfos.Reserve((int)tables.EventTable.Rows);
			propertyDefInfos.Reserve((int)tables.PropertyTable.Rows);
			typeSpecInfos.Reserve((int)tables.TypeSpecTable.Rows);
			methodSpecInfos.Reserve((int)tables.MethodSpecTable.Rows);
		}

		/// <inheritdoc/>
		protected override TypeDef[] GetAllTypeDefs() {
			// All nested types must be after their enclosing type. This is exactly
			// what module.GetTypes() does.
			TypeDef[] types = [.. module.GetTypes()];
			if (!module.IsManifestModule && module is ModuleDefMD readerModule)
				SortNetmoduleTypes(types, readerModule);
			return types;
		}

		// The ExportedType rows of the manifest module have the rids of a netmodule's types, and .NET Framework doesn't check
		// that the type with the rid has the right name: it returns another type if the order has changed. The original types
		// keep their order, new types are last. If a type was removed, the rids of the types after it change: only
		// PreserveTypeDefRids keeps them.
		internal static void SortNetmoduleTypes(TypeDef[] types, ModuleDefMD readerModule) {
			// 0 if it's a new type
			uint GetOriginalRid(TypeDef type) => type is TypeDefMD md && md.ReaderModule == readerModule ? md.OrigRid : 0;

			var keys = new ulong[types.Length];
			for (int i = 0; i < types.Length; i++) {
				var type = types[i];
				uint rid = GetOriginalRid(type);
				if (rid == 0)
					keys[i] = 0x100000000 + (ulong)i;
				else {
					// An enclosing type must be before its nested types
					if (type.DeclaringType is { } declaringType && GetOriginalRid(declaringType) is var declaringTypeRid && (declaringTypeRid == 0 || declaringTypeRid > rid))
						return;
					keys[i] = rid;
				}
			}
			// The first type is always the global type
			if (keys.Length != 0)
				keys[0] = 0;
			Array.Sort(keys, types);
		}

		/// <inheritdoc/>
		protected override void AllocateTypeDefRids() {
			foreach (var type in allTypeDefs) {
				if (type is null)
					continue;
				uint rid = tablesHeap.TypeDefTable.Create(new RawTypeDefRow());
				typeDefInfos.Add(type, rid);
			}
		}

		/// <inheritdoc/>
		protected override void AllocateMemberDefRids() {
			int numTypes = allTypeDefs.Length;
			int typeNum = 0;
			int notifyNum = 0;
			const int numNotifyEvents = 5;
			int notifyAfter = numTypes / numNotifyEvents;

			uint fieldListRid = 1, methodListRid = 1;
			uint eventListRid = 1, propertyListRid = 1;
			uint paramListRid = 1;
			int count;
			foreach (var type in allTypeDefs) {
				if (typeNum++ == notifyAfter && notifyNum < numNotifyEvents) {
					RaiseProgress(Writer.MetadataEvent.AllocateMemberDefRids, (double)typeNum / numTypes);
					notifyNum++;
					notifyAfter = (int)((double)numTypes / numNotifyEvents * (notifyNum + 1));
				}

				if (type is null)
					continue;
				uint typeRid = GetRid(type);
				var typeRow = tablesHeap.TypeDefTable[typeRid];
				typeRow = new RawTypeDefRow(typeRow.Flags, typeRow.Name, typeRow.Namespace, typeRow.Extends, fieldListRid, methodListRid);
				tablesHeap.TypeDefTable[typeRid] = typeRow;

				var fields = type.Fields;
				count = fields.Count;
				for (int i = 0; i < count; i++) {
					var field = fields[i];
					if (field is null)
						continue;
					uint rid = fieldListRid++;
					if (rid != tablesHeap.FieldTable.Create(new RawFieldRow()))
						throw new ModuleWriterException("Invalid field rid");
					fieldDefInfos.Add(field, rid);
				}

				var methods = type.Methods;
				count = methods.Count;
				for (int i = 0; i < count; i++) {
					var method = methods[i];
					if (method is null)
						continue;
					uint rid = methodListRid++;
					var row = new RawMethodRow(0, 0, 0, 0, 0, paramListRid);
					if (rid != tablesHeap.MethodTable.Create(row))
						throw new ModuleWriterException("Invalid method rid");
					methodDefInfos.Add(method, rid);
					foreach (var pd in GetSortedParamDefs(method.ParamDefs)) {
						if (pd is null)
							continue;
						uint pdRid = paramListRid++;
						if (pdRid != tablesHeap.ParamTable.Create(new RawParamRow()))
							throw new ModuleWriterException("Invalid param rid");
						paramDefInfos.Add(pd, pdRid);
					}
				}

				if (!IsEmpty(type.Events)) {
					uint eventMapRid = tablesHeap.EventMapTable.Create(new RawEventMapRow(typeRid, eventListRid));
					eventMapInfos.Add(type, eventMapRid);
					var events = type.Events;
					count = events.Count;
					for (int i = 0; i < count; i++) {
						var evt = events[i];
						if (evt is null)
							continue;
						uint rid = eventListRid++;
						if (rid != tablesHeap.EventTable.Create(new RawEventRow()))
							throw new ModuleWriterException("Invalid event rid");
						eventDefInfos.Add(evt, rid);
					}
				}

				if (!IsEmpty(type.Properties)) {
					uint propertyMapRid = tablesHeap.PropertyMapTable.Create(new RawPropertyMapRow(typeRid, propertyListRid));
					propertyMapInfos.Add(type, propertyMapRid);
					var properties = type.Properties;
					count = properties.Count;
					for (int i = 0; i < count; i++) {
						var prop = properties[i];
						if (prop is null)
							continue;
						uint rid = propertyListRid++;
						if (rid != tablesHeap.PropertyTable.Create(new RawPropertyRow()))
							throw new ModuleWriterException("Invalid property rid");
						propertyDefInfos.Add(prop, rid);
					}
				}
			}
		}

		/// <inheritdoc/>
		public override uint GetRid(TypeRef tr) {
			typeRefInfos.TryGetRid(tr, out uint rid);
			return rid;
		}

		/// <inheritdoc/>
		public override uint GetRid(TypeDef td) {
			if (typeDefInfos.TryGetRid(td, out uint rid))
				return rid;
			if (td is null)
				Error("TypeDef is null");
			else
				Error("TypeDef '{0}' (0x{1:X8}) is not defined in this module '{2}'. A type was removed that is still referenced by this module.", td, td.MDToken.Raw, module);
			return 0;
		}

		/// <inheritdoc/>
		public override uint GetRid(FieldDef fd) {
			if (fieldDefInfos.TryGetRid(fd, out uint rid))
				return rid;
			if (fd is null)
				Error("Field is null");
			else
				Error("Field '{0}' (0x{1:X8}) is not defined in this module '{2}'. A field was removed that is still referenced by this module.", fd, fd.MDToken.Raw, module);
			return 0;
		}

		/// <inheritdoc/>
		public override uint GetRid(MethodDef md) {
			if (methodDefInfos.TryGetRid(md, out uint rid))
				return rid;
			if (md is null)
				Error("Method is null");
			else
				Error("Method '{0}' (0x{1:X8}) is not defined in this module '{2}'. A method was removed that is still referenced by this module.", md, md.MDToken.Raw, module);
			return 0;
		}

		/// <inheritdoc/>
		public override uint GetRid(ParamDef pd) {
			if (paramDefInfos.TryGetRid(pd, out uint rid))
				return rid;
			if (pd is null)
				Error("Param is null");
			else
				Error("Param '{0}' (0x{1:X8}) is not defined in this module '{2}'. A parameter was removed that is still referenced by this module.", pd, pd.MDToken.Raw, module);
			return 0;
		}

		/// <inheritdoc/>
		public override uint GetRid(MemberRef mr) {
			memberRefInfos.TryGetRid(mr, out uint rid);
			return rid;
		}

		/// <inheritdoc/>
		public override uint GetRid(StandAloneSig sas) {
			standAloneSigInfos.TryGetRid(sas, out uint rid);
			return rid;
		}

		/// <inheritdoc/>
		public override uint GetRid(EventDef ed) {
			if (eventDefInfos.TryGetRid(ed, out uint rid))
				return rid;
			if (ed is null)
				Error("Event is null");
			else
				Error("Event '{0}' (0x{1:X8}) is not defined in this module '{2}'. An event was removed that is still referenced by this module.", ed, ed.MDToken.Raw, module);
			return 0;
		}

		/// <inheritdoc/>
		public override uint GetRid(PropertyDef pd) {
			if (propertyDefInfos.TryGetRid(pd, out uint rid))
				return rid;
			if (pd is null)
				Error("Property is null");
			else
				Error("Property '{0}' (0x{1:X8}) is not defined in this module '{2}'. A property was removed that is still referenced by this module.", pd, pd.MDToken.Raw, module);
			return 0;
		}

		/// <inheritdoc/>
		public override uint GetRid(TypeSpec ts) {
			typeSpecInfos.TryGetRid(ts, out uint rid);
			return rid;
		}

		/// <inheritdoc/>
		public override uint GetRid(MethodSpec ms) {
			methodSpecInfos.TryGetRid(ms, out uint rid);
			return rid;
		}

		/// <inheritdoc/>
		protected override uint AddTypeRef(TypeRef? tr) {
			if (tr is null) {
				Error("TypeRef is null");
				return 0;
			}
			if (typeRefInfos.TryGetRid(tr, out uint rid))
				return rid;

			// Add the TypeRefs in the ResolutionScope chain without recursing, outermost first,
			// or a long chain could overflow the stack. The rows are added in the same order
			// as if we had recursed.
			var scopes = GetTypeRefScopesToAdd(tr, typeRefInfos, out bool isLoop);
			if (isLoop)
				Error("TypeRef 0x{0:X8} has an infinite ResolutionScope loop.", tr.MDToken.Raw);
			if (scopes is not null) {
				for (int i = scopes.Count - 1; i >= 0; i--)
					AddTypeRefRow(scopes[i], isLoop && i == scopes.Count - 1);
			}
			return AddTypeRefRow(tr, isLoop && scopes is null);
		}

		// isLoopEnd is true if its ResolutionScope closes an infinite loop, it gets an invalid ResolutionScope
		uint AddTypeRefRow(TypeRef tr, bool isLoopEnd) {
			uint resolutionScope = isLoopEnd ? InvalidTypeRefResolutionScope : AddResolutionScope(tr.ResolutionScope);
			// Adding the ResolutionScope (or an enclosing TypeRef) also adds its custom attributes and they
			// can reference this TypeRef
			if (typeRefInfos.TryGetRid(tr, out uint rid))
				return rid;
			var row = new RawTypeRefRow(resolutionScope,
						stringsHeap.Add(tr.Name),
						stringsHeap.Add(tr.Namespace));
			rid = tablesHeap.TypeRefTable.Add(row);
			typeRefInfos.Add(tr, rid);
			AddCustomAttributes(Table.TypeRef, rid, tr);
			AddCustomDebugInformationList(Table.TypeRef, rid, tr);
			return rid;
		}

		// TypeSpecs that were added again while their signatures were being written
		HashSet<TypeSpec>? reenteredTypeSpecs;

		/// <inheritdoc/>
		protected override uint AddTypeSpec(TypeSpec? ts) {
			if (ts is null) {
				Error("TypeSpec is null");
				return 0;
			}
			if (typeSpecInfos.TryGetRid(ts, out uint rid)) {
				if (rid != 0)
					return rid;
				// Its signature is being written. It's not a loop if we got here through a custom attribute
				// of a type in its signature: try to add it now, its caller will use the same rid.
				reenteredTypeSpecs ??= [];
				if (!reenteredTypeSpecs.Add(ts)) {
					Error("TypeSpec 0x{0:X8} has an infinite TypeSig loop.", ts.MDToken.Raw);
					return 0;
				}
			}
			else
				typeSpecInfos.Add(ts, 0);   // Prevent inf recursion
			var row = new RawTypeSpecRow(GetSignature(ts.TypeSig, ts.ExtraData));
			// Writing the signature can recursively add this TypeSpec through a custom attribute.
			if (typeSpecInfos.TryGetRid(ts, out rid) && rid != 0)
				return rid;
			rid = tablesHeap.TypeSpecTable.Add(row);
			typeSpecInfos.SetRid(ts, rid);
			AddCustomAttributes(Table.TypeSpec, rid, ts);
			AddCustomDebugInformationList(Table.TypeSpec, rid, ts);
			return rid;
		}

		/// <inheritdoc/>
		protected override uint AddMemberRef(MemberRef? mr) {
			if (mr is null) {
				Error("MemberRef is null");
				return 0;
			}

			if (memberRefInfos.TryGetRid(mr, out uint rid))
				return rid;
			var row = new RawMemberRefRow(AddMemberRefParent(mr.Class),
							stringsHeap.Add(mr.Name),
							GetSignature(mr.Signature));
			// Importing the parent can recursively add this member through a custom attribute.
			if (memberRefInfos.TryGetRid(mr, out rid))
				return rid;
			rid = tablesHeap.MemberRefTable.Add(row);
			memberRefInfos.Add(mr, rid);
			AddCustomAttributes(Table.MemberRef, rid, mr);
			AddCustomDebugInformationList(Table.MemberRef, rid, mr);
			return rid;
		}

		/// <inheritdoc/>
		protected override uint AddStandAloneSig(StandAloneSig? sas) {
			if (sas is null) {
				Error("StandAloneSig is null");
				return 0;
			}
			if (standAloneSigInfos.TryGetRid(sas, out uint rid))
				return rid;
			var row = new RawStandAloneSigRow(GetSignature(sas.Signature));
			rid = tablesHeap.StandAloneSigTable.Add(row);
			standAloneSigInfos.Add(sas, rid);
			AddCustomAttributes(Table.StandAloneSig, rid, sas);
			AddCustomDebugInformationList(Table.StandAloneSig, rid, sas);
			return rid;
		}

		/// <inheritdoc/>
		protected override uint AddMethodSpec(MethodSpec? ms) {
			if (ms is null) {
				Error("MethodSpec is null");
				return 0;
			}
			if (methodSpecInfos.TryGetRid(ms, out uint rid))
				return rid;
			var row = new RawMethodSpecRow(AddMethodDefOrRef(ms.Method),
						GetSignature(ms.GenericInstMethodSig));
			rid = tablesHeap.MethodSpecTable.Add(row);
			methodSpecInfos.Add(ms, rid);
			AddCustomAttributes(Table.MethodSpec, rid, ms);
			AddCustomDebugInformationList(Table.MethodSpec, rid, ms);
			return rid;
		}
	}
}
