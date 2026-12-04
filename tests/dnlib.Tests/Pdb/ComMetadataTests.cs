// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Pdb.Dss;
using dnlib.DotNet.Writer;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The native Windows PDB reader and writer ask for some metadata through COM interfaces (IMetaDataImport and
	/// IMetaDataEmit): the names and flags of types and methods, the declaring type of a nested type and the
	/// signature of locals. dnlib's implementations (<see cref="ReaderMetaDataImport"/> for a module that was read,
	/// <see cref="MDEmitter"/> for a module that's written) are plain .NET code, so they're tested on every OS.
	/// </summary>
	public unsafe class ComMetadataTests {
		static readonly Lazy<ModuleDefMD> module = new Lazy<ModuleDefMD>(() => ModuleDefMD.Load(Fixtures.Fixtures.Features.Image));

		// A name is copied with a zero char at its end, but only as many chars as fit
		static string GetName(Action<IntPtr, uint, IntPtr> getName, uint bufferLength, out uint requiredLength) {
			var buffer = new ushort[Math.Max(bufferLength, 1)];
			uint length = 0;
			fixed (ushort* p = buffer)
				getName((IntPtr)p, bufferLength, (IntPtr)(&length));
			requiredLength = length;
			int end = Array.IndexOf(buffer, (ushort)0);
			return new string(buffer.Take(end < 0 ? buffer.Length : end).Select(a => (char)a).ToArray());
		}

		[Fact]
		public void TheReaderReturnsTheNamesOfTypeRefsAndTypeDefs() {
			var md = module.Value;
			using (var import = new ReaderMetaDataImport(md.Metadata)) {
				var typeRef = md.GetTypeRefs().First(a => a.FullName == "System.Object");
				uint resolutionScope = 0;
				import.GetTypeRefProps(typeRef.MDToken.Raw, &resolutionScope, null, 0, null);
				Assert.True(md.TablesStream.TryReadTypeRefRow(typeRef.Rid, out var row));
				Assert.Equal(row.ResolutionScope, resolutionScope);
				Assert.Equal("System.Object", GetName((p, n, l) => import.GetTypeRefProps(typeRef.MDToken.Raw, null, (ushort*)p, n, (uint*)l), 100, out uint length));
				Assert.Equal(13U, length);
				// A buffer that's too small gets the start of the name
				Assert.Equal("Syst", GetName((p, n, l) => import.GetTypeRefProps(typeRef.MDToken.Raw, null, (ushort*)p, n, (uint*)l), 5, out length));
				Assert.Equal(4U, length);
				// Without a buffer, the length of the whole name is returned
				uint totalLength = 0;
				import.GetTypeRefProps(typeRef.MDToken.Raw, null, null, 0, &totalLength);
				Assert.Equal(13U, totalLength);

				var type = md.Find("Features.Code", isReflectionName: true)!;
				uint flags = 0, extends = 0;
				import.GetTypeDefProps(type.MDToken.Raw, null, 0, null, &flags, &extends);
				Assert.Equal((uint)type.Attributes, flags);
				Assert.NotEqual(0U, extends);
				Assert.Equal("Features.Code", GetName((p, n, l) => import.GetTypeDefProps(type.MDToken.Raw, (ushort*)p, n, (uint*)l, null, null), 100, out _));

				// A token of another table or a row that doesn't exist
				Assert.Throws<ArgumentException>(() => import.GetTypeRefProps(type.MDToken.Raw, null, null, 0, null));
				Assert.Throws<ArgumentException>(() => import.GetTypeDefProps(typeRef.MDToken.Raw, null, 0, null, null, null));
				Assert.Throws<ArgumentException>(() => import.GetTypeRefProps(0x01FFFFFF, null, null, 0, null));
				Assert.Throws<ArgumentException>(() => import.GetTypeDefProps(0x02FFFFFF, null, 0, null, null, null));
			}
		}

		// The signature of the locals of a method is a pointer to the bytes in the #Blob heap
		[Fact]
		public void TheReaderReturnsTheSignatureOfAStandAloneSig() {
			var md = module.Value;
			Assert.True(md.TablesStream.TryReadStandAloneSigRow(1, out var row));
			var expected = md.BlobStream.Read(row.Signature)!;
			using (var import = new ReaderMetaDataImport(md.Metadata)) {
				byte* signature = null;
				uint size = 0;
				import.GetSigFromToken(new MDToken(Table.StandAloneSig, 1).Raw, &signature, &size);

				Assert.Equal((uint)expected.Length, size);
				var bytes = new byte[size];
				System.Runtime.InteropServices.Marshal.Copy((IntPtr)signature, bytes, 0, bytes.Length);
				Assert.Equal(expected, bytes);
				Assert.Throws<ArgumentException>(() => import.GetSigFromToken(new MDToken(Table.TypeDef, 1).Raw, null, null));
				Assert.Throws<ArgumentException>(() => import.GetSigFromToken(new MDToken(Table.StandAloneSig, 0xFFFFFF).Raw, null, null));
			}
		}

		// While a module is written, the emitter knows the new tokens of the types and methods
		[Fact]
		public void TheEmitterReturnsTheNamesAndTokensOfTheWrittenModule() {
			var md = module.Value;
			var options = new ModuleWriterOptions(md);
			bool asked = false;
			options.WriterEvent += (sender, e) => {
				if (e.Event != ModuleWriterEvent.End)
					return;
				var metadata = e.Writer.Metadata;
				var emitter = new MDEmitter(metadata);
				var nested = md.GetTypes().First(a => a.DeclaringType is not null);
				var method = nested.DeclaringType!.Methods.First();
				uint nestedToken = new MDToken(Table.TypeDef, metadata.GetRid(nested)).Raw;
				uint declaringToken = new MDToken(Table.TypeDef, metadata.GetRid(nested.DeclaringType)).Raw;
				uint methodToken = new MDToken(Table.Method, metadata.GetRid(method)).Raw;

				uint enclosing = 0;
				emitter.GetNestedClassProps(nestedToken, &enclosing);
				Assert.Equal(declaringToken, enclosing);
				emitter.GetNestedClassProps(declaringToken, &enclosing);
				Assert.Equal(nested.DeclaringType.DeclaringType is null ? 0U : 1U, enclosing == 0 ? 0U : 1U);

				uint flags = 0;
				emitter.GetTypeDefProps(declaringToken, null, 0, null, &flags, null);
				Assert.Equal((uint)nested.DeclaringType.Attributes, flags);
				Assert.Equal(nested.DeclaringType.Name.String, GetName((p, n, l) => emitter.GetTypeDefProps(declaringToken, (ushort*)p, n, (uint*)l, null, null), 100, out _).Split('.').Last());

				uint declaringType = 0, attributes = 0, rva = 0, implFlags = 0, sigSize = 1;
				IntPtr sig;
				emitter.GetMethodProps(methodToken, &declaringType, null, 0, null, &attributes, &sig, &sigSize, &rva, &implFlags);
				Assert.Equal(declaringToken, declaringType);
				Assert.Equal((uint)method.Attributes, attributes);
				Assert.Equal((uint)method.ImplAttributes, implFlags);
				Assert.Equal(0U, sigSize);
				Assert.Equal(method.Name.String, GetName((p, n, l) => emitter.GetMethodProps(methodToken, null, (ushort*)p, n, (uint*)l, null, null, null, null, null), 100, out uint nameLength));
				Assert.Equal((uint)method.Name.String.Length + 1, nameLength);

				Assert.Throws<ArgumentException>(() => emitter.GetMethodProps(declaringToken, null, null, 0, null, null, null, null, null, null));
				Assert.Throws<ArgumentException>(() => emitter.GetTypeDefProps(methodToken, null, 0, null, null, null));
				Assert.Throws<ArgumentException>(() => emitter.GetNestedClassProps(methodToken, null));
				((IMetaDataEmit)emitter).GetTokenFromSig(IntPtr.Zero, 0, out uint sigToken);
				Assert.Equal(0x11000000U, sigToken);
				asked = true;
			};

			md.Write(new MemoryStream(), options);

			Assert.True(asked);
		}

		// The native PDB writer only asks the emitter for type and method names, the enclosing type and a token
		// for a local signature. All other IMetaDataEmit methods throw NotImplementedException.
		[Fact]
		public void TheEmitterDoesNotImplementTheMethodsThePdbWriterDoesNotCall() {
			var md = module.Value;
			var options = new ModuleWriterOptions(md);
			int count = 0;
			options.WriterEvent += (sender, e) => {
				if (e.Event != ModuleWriterEvent.End)
					return;
				IMetaDataEmit emitter = new MDEmitter(e.Writer.Metadata);
				var calls = new Action[] {
					() => emitter.SetModuleProps("a"),
					() => emitter.Save("a", 0),
					() => emitter.SaveToStream(null!, 0),
					() => emitter.GetSaveSize(0, out _),
					() => emitter.DefineTypeDef("a", 0, 0, null!, out _),
					() => emitter.DefineNestedType("a", 0, 0, null!, 0, out _),
					() => emitter.SetHandler(null!),
					() => emitter.DefineMethod(0, "a", 0, IntPtr.Zero, 0, 0, 0, out _),
					() => emitter.DefineMethodImpl(0, 0, 0),
					() => emitter.DefineTypeRefByName(0, "a", out _),
					() => emitter.DefineImportType(IntPtr.Zero, IntPtr.Zero, 0, null!, 0, IntPtr.Zero, out _),
					() => emitter.DefineMemberRef(0, "a", IntPtr.Zero, 0, out _),
					() => emitter.DefineImportMember(IntPtr.Zero, IntPtr.Zero, 0, null!, 0, IntPtr.Zero, 0, out _),
					() => emitter.DefineEvent(0, "a", 0, 0, 0, 0, 0, null!, out _),
					() => emitter.SetClassLayout(0, 0, IntPtr.Zero, 0),
					() => emitter.DeleteClassLayout(0),
					() => emitter.SetFieldMarshal(0, IntPtr.Zero, 0),
					() => emitter.DeleteFieldMarshal(0),
					() => emitter.DefinePermissionSet(0, 0, IntPtr.Zero, 0, out _),
					() => emitter.SetRVA(0, 0),
					() => emitter.DefineModuleRef("a", out _),
					() => emitter.SetParent(0, 0),
					() => emitter.GetTokenFromTypeSpec(IntPtr.Zero, 0, out _),
					() => emitter.SaveToMemory(IntPtr.Zero, 0),
					() => emitter.DefineUserString("a", 1, out _),
					() => emitter.DeleteToken(0),
					() => emitter.SetMethodProps(0, 0, 0, 0),
					() => emitter.SetTypeDefProps(0, 0, 0, null!),
					() => emitter.SetEventProps(0, 0, 0, 0, 0, 0, null!),
					() => emitter.SetPermissionSetProps(0, 0, IntPtr.Zero, 0, out _),
					() => emitter.DefinePinvokeMap(0, 0, "a", 0),
					() => emitter.SetPinvokeMap(0, 0, "a", 0),
					() => emitter.DeletePinvokeMap(0),
					() => emitter.DefineCustomAttribute(0, 0, IntPtr.Zero, 0, out _),
					() => emitter.SetCustomAttributeValue(0, IntPtr.Zero, 0),
					() => emitter.DefineField(0, "a", 0, IntPtr.Zero, 0, 0, IntPtr.Zero, 0, out _),
					() => emitter.DefineProperty(0, "a", 0, IntPtr.Zero, 0, 0, IntPtr.Zero, 0, 0, 0, null!, out _),
					() => emitter.DefineParam(0, 0, "a", 0, 0, IntPtr.Zero, 0, out _),
					() => emitter.SetFieldProps(0, 0, 0, IntPtr.Zero, 0),
					() => emitter.SetPropertyProps(0, 0, 0, IntPtr.Zero, 0, 0, 0, null!),
					() => emitter.SetParamProps(0, "a", 0, 0, IntPtr.Zero, 0),
					() => emitter.DefineSecurityAttributeSet(0, IntPtr.Zero, 0, out _),
					() => emitter.ApplyEditAndContinue(null!),
					() => emitter.TranslateSigWithScope(IntPtr.Zero, IntPtr.Zero, 0, null!, IntPtr.Zero, 0, IntPtr.Zero, null!, IntPtr.Zero, 0, out _),
					() => emitter.SetMethodImplFlags(0, 0),
					() => emitter.SetFieldRVA(0, 0),
					() => emitter.Merge(null!, IntPtr.Zero, null!),
					() => emitter.MergeEnd(),
				};
				foreach (var call in calls) {
					Assert.Throws<NotImplementedException>(call);
					count++;
				}
			};

			md.Write(new MemoryStream(), options);

			Assert.Equal(48, count);
		}

		// The native PDB reader and writer only call some IMetaDataImport methods. The others throw
		// NotImplementedException, in the emitter and in the reader's import.
		[Fact]
		public void TheMetadataImportDoesNotImplementTheMethodsThePdbReaderAndWriterDoNotCall() {
			var md = module.Value;
			var options = new ModuleWriterOptions(md);
			int count = 0;
			options.WriterEvent += (sender, e) => {
				if (e.Event != ModuleWriterEvent.End)
					return;
				var emitter = new MDEmitter(e.Writer.Metadata);
				IMetaDataImport import = emitter;
				var handle = IntPtr.Zero;
				var guid = Guid.Empty;
				var calls = new Action[] {
				() => import.CloseEnum(IntPtr.Zero),
				() => import.CountEnum(IntPtr.Zero, out _),
				() => import.ResetEnum(IntPtr.Zero, 0),
				() => import.EnumTypeDefs(ref handle, null!, 0, out _),
				() => import.EnumInterfaceImpls(ref handle, 0, null!, 0, out _),
				() => import.EnumTypeRefs(ref handle, null!, 0, out _),
				() => import.FindTypeDefByName("a", 0, out _),
				() => import.GetScopeProps(IntPtr.Zero, 0, out _, out _),
				() => import.GetModuleFromScope(out _),
				() => import.GetInterfaceImplProps(0, out _, out _),
				() => import.ResolveTypeRef(0, ref guid, out _, out _),
				() => import.EnumMembers(ref handle, 0, null!, 0, out _),
				() => import.EnumMembersWithName(ref handle, 0, "a", null!, 0, out _),
				() => import.EnumMethods(ref handle, 0, null!, 0, out _),
				() => import.EnumMethodsWithName(ref handle, 0, "a", null!, 0, out _),
				() => import.EnumFields(ref handle, 0, null!, 0, out _),
				() => import.EnumFieldsWithName(ref handle, 0, "a", null!, 0, out _),
				() => import.EnumParams(ref handle, 0, null!, 0, out _),
				() => import.EnumMemberRefs(ref handle, 0, null!, 0, out _),
				() => import.EnumMethodImpls(ref handle, 0, null!, null!, 0, out _),
				() => import.EnumPermissionSets(ref handle, 0, 0, null!, 0, out _),
				() => import.FindMember(0, "a", IntPtr.Zero, 0, out _),
				() => import.FindMethod(0, "a", IntPtr.Zero, 0, out _),
				() => import.FindField(0, "a", IntPtr.Zero, 0, out _),
				() => import.FindMemberRef(0, "a", IntPtr.Zero, 0, out _),
				() => import.GetMemberRefProps(0, out _, IntPtr.Zero, 0, out _, out _, out _),
				() => import.EnumProperties(ref handle, 0, null!, 0, out _),
				() => import.EnumEvents(ref handle, 0, null!, 0, out _),
				() => import.GetEventProps(0, out _, IntPtr.Zero, 0, out _, out _, out _, out _, out _, out _, null!, 0, out _),
				() => import.EnumMethodSemantics(ref handle, 0, null!, 0, out _),
				() => import.GetMethodSemantics(0, 0, out _),
				() => import.GetClassLayout(0, out _, IntPtr.Zero, 0, out _, out _),
				() => import.GetFieldMarshal(0, out _, out _),
				() => import.GetRVA(0, out _, out _),
				() => import.GetPermissionSetProps(0, out _, out _, out _),
				() => import.GetModuleRefProps(0, IntPtr.Zero, 0, out _),
				() => import.EnumModuleRefs(ref handle, null!, 0, out _),
				() => import.GetTypeSpecFromToken(0, out _, out _),
				() => import.GetNameFromToken(0, out _),
				() => import.EnumUnresolvedMethods(ref handle, null!, 0, out _),
				() => import.GetUserString(0, IntPtr.Zero, 0, out _),
				() => import.GetPinvokeMap(0, out _, IntPtr.Zero, 0, out _, out _),
				() => import.EnumSignatures(ref handle, null!, 0, out _),
				() => import.EnumTypeSpecs(ref handle, null!, 0, out _),
				() => import.EnumUserStrings(ref handle, null!, 0, out _),
				() => import.GetParamForMethodIndex(0, 0, out _),
				() => import.EnumCustomAttributes(ref handle, 0, 0, null!, 0, out _),
				() => import.GetCustomAttributeProps(0, out _, out _, out _, out _),
				() => import.FindTypeRef(0, "a", out _),
				() => import.GetMemberProps(0, out _, IntPtr.Zero, 0, out _, out _, out _, out _, out _, out _, out _, out _, out _),
				() => import.GetFieldProps(0, out _, IntPtr.Zero, 0, out _, out _, out _, out _, out _, out _, out _),
				() => import.GetPropertyProps(0, out _, IntPtr.Zero, 0, out _, out _, out _, out _, out _, out _, out _, out _, out _, null!, 0, out _),
				() => import.GetParamProps(0, out _, out _, IntPtr.Zero, 0, out _, out _, out _, out _, out _),
				() => import.GetCustomAttributeByName(0, "a", out _, out _),
				() => import.IsValidToken(0),
				() => import.GetNativeCallConvFromSig(IntPtr.Zero, 0, out _),
				() => import.IsGlobal(0, out _),
				};
				foreach (var call in calls) {
					Assert.Throws<NotImplementedException>(call);
					count++;
				}
				// The emitter has no signatures and no type references
				Assert.Throws<NotImplementedException>(() => emitter.GetSigFromToken(0x11000001, null, null));
				Assert.Throws<NotImplementedException>(() => emitter.GetTypeRefProps(0x01000001, null, null, 0, null));
			};

			md.Write(new MemoryStream(), options);

			Assert.Equal(57, count);
			// The reader's import doesn't return the properties of a method or the enclosing type of a nested type
			using (var import = new ReaderMetaDataImport(md.Metadata)) {
				Assert.Throws<NotImplementedException>(() => import.GetMethodProps(0x06000001, null, null, 0, null, null, null, null, null, null));
				Assert.Throws<NotImplementedException>(() => import.GetNestedClassProps(0x02000002, null));
			}
		}
	}
}
