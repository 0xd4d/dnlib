// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Reading {
	/// <summary>
	/// <see cref="ModuleDefMD"/> returns the object of a metadata token (<c>ResolveToken()</c>), of a coded
	/// token (a row number and a few bits that say which table it's in, ECMA-335 II.24.2.6), and the
	/// signature or other blob of a row (<c>ReadBlob()</c>)
	/// </summary>
	public class TokenResolutionTests {
		static readonly ModuleDefMD module = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);

		// One method of ModuleDefMD for every kind of coded token
		static readonly Dictionary<CodedToken, Func<uint, object?>> resolvers = new() {
			{ CodedToken.TypeDefOrRef, a => module.ResolveTypeDefOrRef(a) },
			{ CodedToken.HasConstant, a => module.ResolveHasConstant(a) },
			{ CodedToken.HasCustomAttribute, a => module.ResolveHasCustomAttribute(a) },
			{ CodedToken.HasFieldMarshal, a => module.ResolveHasFieldMarshal(a) },
			{ CodedToken.HasDeclSecurity, a => module.ResolveHasDeclSecurity(a) },
			{ CodedToken.MemberRefParent, a => module.ResolveMemberRefParent(a) },
			{ CodedToken.HasSemantic, a => module.ResolveHasSemantic(a) },
			{ CodedToken.MethodDefOrRef, a => module.ResolveMethodDefOrRef(a) },
			{ CodedToken.MemberForwarded, a => module.ResolveMemberForwarded(a) },
			{ CodedToken.Implementation, a => module.ResolveImplementation(a) },
			{ CodedToken.CustomAttributeType, a => module.ResolveCustomAttributeType(a) },
			{ CodedToken.ResolutionScope, a => module.ResolveResolutionScope(a) },
			{ CodedToken.TypeOrMethodDef, a => module.ResolveTypeOrMethodDef(a) },
		};

		[Fact]
		public void CodedTokenIsTheRowOfItsToken() {
			int checkedTokens = 0;
			foreach (var pair in resolvers) {
				var codedToken = pair.Key;
				foreach (var table in codedToken.TableTypes) {
					// Three of the five bit patterns of a CustomAttributeType aren't used. The list has table 0
					// (Module) for them.
					if (codedToken == CodedToken.CustomAttributeType && table == Table.Module)
						continue;
					// Not every table has rows
					var mdTable = module.TablesStream.Get(table);
					if (mdTable is null || mdTable.Rows == 0)
						continue;
					foreach (uint rid in new[] { 1U, mdTable.Rows }) {
						var token = new MDToken(table, rid);
						Assert.True(codedToken.Encode(token, out uint encoded));

						var resolved = pair.Value(encoded);

						// Not always the same object: a row whose signature can use a generic parameter (eg. an
						// InterfaceImpl or a MemberRef) gets a new object every time
						Assert.True(resolved is not null, $"Table {table}, row {rid}");
						Assert.Equal(module.ResolveToken(token)!.GetType(), resolved.GetType());
						Assert.Equal(token, ((IMDTokenProvider)resolved).MDToken);
						checkedTokens++;
					}
				}
			}
			Assert.True(checkedTokens > 40, $"Only {checkedTokens} tokens were checked");
		}

		[Fact]
		public void CodedTokenOfARowThatDoesNotExistIsNull() {
			foreach (var pair in resolvers) {
				var codedToken = pair.Key;
				// The first tag of CustomAttributeType is unused
				var table = codedToken == CodedToken.CustomAttributeType ? Table.Method : codedToken.TableTypes[0];
				uint rows = module.TablesStream.Get(table)!.Rows;

				Assert.True(codedToken.Encode(new MDToken(table, rows + 1), out uint afterLastRow));
				Assert.Null(pair.Value(afterLastRow));
				Assert.True(codedToken.Encode(new MDToken(table, 0), out uint rowZero));
				Assert.Null(pair.Value(rowZero));
			}
		}

		// A file should only have one Module row, but the runtimes load a file with two of them. The scope of a TypeRef can be any
		// of them: the type is in the module that has the TypeRef.
		[Fact]
		public void EveryModuleRowIsTheScopeOfTheCurrentModule() {
			const string source = "public static class Program { public static int Main() => Target.Get(); } public static class Target { public static int Get() => 42; }";
			byte[] image;
			using (var original = ModuleDefMD.Load(CSharpCompiler.Compile(source, new CSharpCompilerOptions { OutputKind = Microsoft.CodeAnalysis.OutputKind.ConsoleApplication }).Image)) {
				var call = original.EntryPoint!.Body!.Instructions.Single(a => a.Operand is IMethod);
				call.Operand = new MemberRefUser(original, "Get", MethodSig.CreateStatic(original.CorLibTypes.Int32), new TypeRefUser(original, string.Empty, "Target", original));
				var options = new ModuleWriterOptions(original);
				options.WriterEvent += (sender, e) => {
					if (e.Event != ModuleWriterEvent.MDEndCreateTables)
						return;
					var tables = e.Writer.Metadata.TablesHeap;
					var row = tables.ModuleTable[1];
					Assert.Equal(2U, tables.ModuleTable.Create(new RawModuleRow(0, row.Name, row.Mvid, 0, 0)));
					uint rid = Enumerable.Range(1, tables.TypeRefTable.Rows).Select(a => (uint)a).Single(a => tables.TypeRefTable[a].ResolutionScope == 1 << 2);
					tables.TypeRefTable[rid] = new RawTypeRefRow(2 << 2, tables.TypeRefTable[rid].Name, tables.TypeRefTable[rid].Namespace);
				};
				var stream = new MemoryStream();
				original.Write(stream, options);
				image = stream.ToArray();
			}
			Assert.Equal(42, AssemblyRunner.RunEntryPoint(image));

			using var module = ModuleDefMD.Load(image, ModuleDef.CreateModuleContext());
			Assert.Equal(2U, module.TablesStream.ModuleTable.Rows);
			// It's another object if the row is needed and not the scope
			Assert.NotSame(module, module.ResolveModule(2));
			var typeRef = module.GetTypeRefs().Single(a => a.Name == "Target");
			Assert.Equal(2U << 2, module.TablesStream.TryReadTypeRefRow(typeRef.Rid, out var typeRefRow) ? typeRefRow.ResolutionScope : 0);
			Assert.Same(module, typeRef.ResolutionScope);
			var target = module.Find("Target", isReflectionName: true);
			Assert.Same(target, typeRef.Resolve());
			Assert.Same(target!.FindMethod("Get"), module.EntryPoint!.Body!.Instructions.Select(a => a.Operand).OfType<MemberRef>().Single().ResolveMethod());

			// They failed: "must be referenced with a ModuleRef"
			foreach (var flags in new[] { default, MetadataFlags.PreserveAll }) {
				var options = new ModuleWriterOptions(module);
				options.MetadataOptions.Flags |= flags;
				var stream = new MemoryStream();
				module.Write(stream, options);
				CheckWrittenFile(stream.ToArray());

				var nativeOptions = new NativeModuleWriterOptions(module, optimizeImageSize: true);
				nativeOptions.MetadataOptions.Flags |= flags;
				stream = new MemoryStream();
				module.NativeWrite(stream, nativeOptions);
				CheckWrittenFile(stream.ToArray());
			}

			static void CheckWrittenFile(byte[] file) {
				Assert.Equal(42, AssemblyRunner.RunEntryPoint(file));
				using var written = ModuleDefMD.Load(file);
				Assert.Equal(1U, written.TablesStream.ModuleTable.Rows);
				Assert.Same(written, written.GetTypeRefs().Single(a => a.Name == "Target").ResolutionScope);
			}
		}

		// A coded token whose tag bits name no table (eg. tag 3 of a HasConstant, which only has 3 tables), and one
		// whose rid is too big for a token, are invalid
		[Fact]
		public void CodedTokenWithAnInvalidTagOrRidIsNull() {
			foreach (var pair in resolvers) {
				var codedToken = pair.Key;
				for (uint tag = (uint)codedToken.TableTypes.Length; tag < (1U << codedToken.Bits); tag++)
					Assert.Null(pair.Value((1U << codedToken.Bits) | tag));
				Assert.Null(pair.Value(uint.MaxValue));
			}
			// The tags of a CustomAttributeType that aren't used
			Assert.Null(module.ResolveCustomAttributeType((1U << 3) | 0));
			Assert.Null(module.ResolveCustomAttributeType((1U << 3) | 4));
		}

		[Fact]
		public void TokenOfEveryTableWithObjectsIsResolved() {
			var tablesWithObjects = new[] {
				Table.Module, Table.TypeRef, Table.TypeDef, Table.Field, Table.Method, Table.Param, Table.InterfaceImpl,
				Table.MemberRef, Table.StandAloneSig, Table.Event, Table.Property, Table.ModuleRef, Table.TypeSpec,
				Table.Assembly, Table.AssemblyRef, Table.ExportedType, Table.GenericParam, Table.MethodSpec, Table.GenericParamConstraint,
			};
			foreach (var table in tablesWithObjects) {
				uint rows = module.TablesStream.Get(table)!.Rows;
				if (rows == 0)
					continue;

				var first = module.ResolveToken(new MDToken(table, 1));
				var last = module.ResolveToken(new MDToken(table, rows));

				Assert.True(first is not null && last is not null, $"Table {table}");
				Assert.Equal(new MDToken(table, 1), first.MDToken);
				Assert.Equal(new MDToken(table, rows), last.MDToken);
				Assert.Null(module.ResolveToken(new MDToken(table, rows + 1)));
				Assert.Null(module.ResolveToken(new MDToken(table, 0)));
			}
			// A table without an object for its rows
			Assert.Null(module.ResolveToken(new MDToken(Table.CustomAttribute, 1)));
		}

		// The same object every time, also from several kinds of tokens
		[Fact]
		public void DefinitionsAreResolvedToTheSameObject() {
			var type = module.Find("Features.Code", isReflectionName: true)!;
			var method = type.Methods[0];

			Assert.Same(type, module.ResolveToken(type.MDToken));
			Assert.Same(type, module.ResolveTypeDef(type.Rid));
			Assert.Same(method, module.ResolveToken(method.MDToken.Raw));
			Assert.Same(method, module.ResolveMethod(method.Rid));
		}

		// Rows that aren't types or members: the interfaces of a type and the constraints of a generic parameter
		[Fact]
		public void InterfaceImplAndGenericParamConstraintRowsAreResolved() {
			var tables = module.TablesStream;
			Assert.True(tables.InterfaceImplTable.Rows > 0 && tables.GenericParamConstraintTable.Rows > 0);

			for (uint rid = 1; rid <= tables.InterfaceImplTable.Rows; rid++) {
				Assert.True(tables.TryReadInterfaceImplRow(rid, out var row));
				var interfaceImpl = module.ResolveInterfaceImpl(rid)!;
				Assert.Equal(rid, interfaceImpl.Rid);
				Assert.Contains(module.ResolveTypeDef(row.Class)!.Interfaces, a => a.Rid == rid);
				// An object that has a generic parameter knows the owner of the parameter, so every caller gets
				// its own object. All others are created once.
				bool isOneObject = !((IContainsGenericParameter)interfaceImpl).ContainsGenericParameter;
				Assert.Equal(isOneObject, ReferenceEquals(interfaceImpl, module.ResolveInterfaceImpl(rid, new GenericParamContext())));
				if (isOneObject)
					Assert.Contains(interfaceImpl, module.ResolveTypeDef(row.Class)!.Interfaces);
				Assert.True(CodedToken.TypeDefOrRef.Decode(row.Interface, out MDToken interfaceToken));
				Assert.Equal(interfaceToken, interfaceImpl.Interface.MDToken);
			}
			for (uint rid = 1; rid <= tables.GenericParamConstraintTable.Rows; rid++) {
				Assert.True(tables.TryReadGenericParamConstraintRow(rid, out var row));
				var constraint = module.ResolveGenericParamConstraint(rid)!;
				Assert.Equal(rid, constraint.Rid);
				Assert.Equal(rid, module.ResolveGenericParamConstraint(rid, new GenericParamContext())!.Rid);
				Assert.Contains(module.ResolveGenericParam(row.Owner)!.GenericParamConstraints, a => a.Rid == rid);
			}
			Assert.Null(module.ResolveInterfaceImpl(0));
			Assert.Null(module.ResolveInterfaceImpl(tables.InterfaceImplTable.Rows + 1));
			Assert.Null(module.ResolveGenericParamConstraint(0));
			Assert.Null(module.ResolveGenericParamConstraint(tables.GenericParamConstraintTable.Rows + 1));
			Assert.Null(module.ResolveGenericParam(0));
		}

		// ReadCilBody() reads the code at an RVA: the same instructions as the body of the method that's there
		[Fact]
		public void CilBodyIsReadFromAnRva() {
			int count = 0;
			foreach (var method in module.GetTypes().SelectMany(a => a.Methods).Where(a => a.HasBody)) {
				var body = module.ReadCilBody(method.Parameters, method.RVA, GenericParamContext.Create(method));

				Assert.NotSame(method.Body, body);
				Assert.Equal(method.Body!.Instructions.Select(a => a.ToString()).ToArray(), body.Instructions.Select(a => a.ToString()).ToArray());
				Assert.Equal(method.Body.MaxStack, body.MaxStack);
				Assert.Equal(method.Body.Variables.Count, body.Variables.Count);
				Assert.Equal(method.Body.ExceptionHandlers.Count, body.ExceptionHandlers.Count);
				count++;
			}
			Assert.True(count > 50);

			// Without the method, a generic parameter in an operand has no owner: it's only a number
			var genericMethod = module.GetTypes().SelectMany(a => a.Methods).First(a => a.HasBody && a.Body.Instructions.Any(i => i.Operand is IField field && field.DeclaringType!.FullName.Contains("<T>")));
			var bodyWithoutOwner = module.ReadCilBody(genericMethod.Parameters, genericMethod.RVA);
			Assert.Contains(bodyWithoutOwner.Instructions, a => a.Operand is IField field && field.DeclaringType!.FullName.Contains("<!0>"));

			// No code: an empty body
			Assert.Empty(module.ReadCilBody([], 0).Instructions);
			Assert.Empty(module.ReadCilBody([], (dnlib.PE.RVA)0x7FFFFFF0).Instructions);
		}

		[Fact]
		public void ReadBlobReturnsTheSignatureOfARow() {
			var type = module.Find("Features.Code", isReflectionName: true)!;
			var field = module.GetTypes().SelectMany(a => a.Fields).First();
			var method = type.Methods.First(a => a.MethodSig.Params.Count == 0 && a.IsStatic);

			// A field signature starts with 6, a static method without generic parameters with 0
			Assert.Equal(6, module.ReadBlob(field.MDToken.Raw)![0]);
			Assert.Equal(new byte[] { 0, 0 }, module.ReadBlob(method.MDToken.Raw)!.Take(2));
			Assert.NotEmpty(module.ReadBlob(new MDToken(Table.MemberRef, 1).Raw)!);
			Assert.NotEmpty(module.ReadBlob(new MDToken(Table.CustomAttribute, 1).Raw)!);
			Assert.NotEmpty(module.ReadBlob(new MDToken(Table.StandAloneSig, 1).Raw)!);
			Assert.NotEmpty(module.ReadBlob(new MDToken(Table.TypeSpec, 1).Raw)!);
			Assert.NotEmpty(module.ReadBlob(new MDToken(Table.MethodSpec, 1).Raw)!);
			Assert.NotEmpty(module.ReadBlob(new MDToken(Table.Property, 1).Raw)!);
			Assert.NotEmpty(module.ReadBlob(new MDToken(Table.Constant, 1).Raw)!);
			// The assembly has no public key, the reference to the core library has a public key token
			Assert.Empty(module.ReadBlob(new MDToken(Table.Assembly, 1).Raw)!);
			Assert.Equal(8, module.ReadBlob(module.CorLibTypes.AssemblyRef.MDToken.Raw)!.Length);
		}

		[Fact]
		public void ReadBlobOfARowThatDoesNotExistIsNull() {
			Assert.Null(module.ReadBlob(new MDToken(Table.Field, 0).Raw));
			Assert.Null(module.ReadBlob(new MDToken(Table.Method, module.TablesStream.MethodTable.Rows + 1).Raw));
			// A table whose rows have no blob
			Assert.Null(module.ReadBlob(new MDToken(Table.TypeDef, 1).Raw));
		}

		// The same blobs as System.Reflection.Metadata reads
		[Fact]
		public void ReadBlobReturnsWhatAnotherReaderReturns() {
			using var peReader = new System.Reflection.PortableExecutable.PEReader(System.Collections.Immutable.ImmutableArray.Create(Fixtures.Fixtures.Features.Image));
			var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(peReader);
			foreach (var handle in reader.MethodDefinitions) {
				int token = System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(handle);
				Assert.Equal(reader.GetBlobBytes(reader.GetMethodDefinition(handle).Signature), module.ReadBlob((uint)token));
			}
			foreach (var handle in reader.FieldDefinitions) {
				int token = System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(handle);
				Assert.Equal(reader.GetBlobBytes(reader.GetFieldDefinition(handle).Signature), module.ReadBlob((uint)token));
			}
			foreach (var handle in reader.MemberReferences) {
				int token = System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(handle);
				Assert.Equal(reader.GetBlobBytes(reader.GetMemberReference(handle).Signature), module.ReadBlob((uint)token));
			}
			foreach (var handle in reader.CustomAttributes) {
				int token = System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(handle);
				Assert.Equal(reader.GetBlobBytes(reader.GetCustomAttribute(handle).Value), module.ReadBlob((uint)token));
			}
		}

		// The marshalling info of a field and the hash of a file are blobs too
		[Fact]
		public void ReadBlobReturnsTheMarshallingInfoAndTheHashOfAFile() {
			var created = new dnlib.Tests.Writer.CreatedModule();
			var field = created.AddField("Field", created.Module.CorLibTypes.Int32);
			field.MarshalType = new MarshalType(NativeType.I4);
			var hash = new byte[] { 1, 2, 3, 4 };
			created.Module.Resources.Add(new LinkedResource("Linked", new FileDefUser("Linked.bin", dnlib.DotNet.FileAttributes.ContainsNoMetadata, hash), ManifestResourceAttributes.Public));

			using var read = created.WriteAndRead();
			Assert.Equal(new[] { (byte)NativeType.I4 }, read.ReadBlob(new MDToken(Table.FieldMarshal, 1).Raw));
			Assert.Equal(hash, read.ReadBlob(new MDToken(Table.File, 1).Raw));
			Assert.Null(read.ReadBlob(new MDToken(Table.FieldMarshal, 2).Raw));
			Assert.Null(read.ReadBlob(new MDToken(Table.File, 2).Raw));
		}

		[Fact]
		public void ReadCustomAttributeOfARowThatDoesNotExistIsNull() {
			Assert.NotNull(module.ReadCustomAttribute(1));
			Assert.Null(module.ReadCustomAttribute(0));
			Assert.Null(module.ReadCustomAttribute(module.TablesStream.CustomAttributeTable.Rows + 1));
		}
	}
}
