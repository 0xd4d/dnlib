// dnlib: See LICENSE.txt for more info

using System;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.PE;
using Metadata = dnlib.DotNet.MD.Metadata;
using Xunit;

namespace dnlib.Tests.Reading {
	/// <summary>
	/// The lookups of <see cref="Metadata"/> that find the rows that belong to a row (the custom attributes of a
	/// type, the owner of a field, ...), with a row of a table that can't have them or a row that doesn't exist,
	/// and the helpers of the tables: coded tokens, columns and table sizes.
	/// </summary>
	public class MetadataLookupTests {
		static readonly ModuleDefMD module = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);
		static Metadata Metadata => module.Metadata;

		// The Assembly table can't have generic parameters, a field marshal or a constant, and no table has its
		// rows' custom attributes in the table number 0x3F
		[Fact]
		public void ARowOfATableThatCanNotHaveTheRowsHasNone() {
			Assert.Equal(0, Metadata.GetGenericParamRidList(Table.Assembly, 1).Count);
			Assert.Equal(0, Metadata.GetCustomAttributeRidList((Table)0x3F, 1).Count);
			Assert.Equal(0, Metadata.GetDeclSecurityRidList(Table.Field, 1).Count);
			Assert.Equal(0, Metadata.GetMethodSemanticsRidList(Table.TypeDef, 1).Count);
			Assert.Equal(0U, Metadata.GetFieldMarshalRid(Table.TypeDef, 1));
			Assert.Equal(0U, Metadata.GetImplMapRid(Table.TypeDef, 1));
			Assert.Equal(0U, Metadata.GetConstantRid(Table.TypeDef, 1));
		}

		// The nested types of a type are found in the NestedClass table. A type without nested types has none.
		[Fact]
		public void TheNestedTypesOfATypeAreFound() {
			using var expected = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);
			using var newModule = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);
			var outer = expected.GetTypes().First(a => a.NestedTypes.Count > 0);
			var withoutNestedTypes = expected.GetTypes().First(a => a.NestedTypes.Count == 0);
			// The module's types haven't been read, so this creates the list of nested types
			var nested = newModule.Metadata.GetNestedClassRidList(outer.Rid);
			Assert.Equal(outer.NestedTypes.Select(a => a.Rid).OrderBy(a => a), Enumerable.Range(0, nested.Count).Select(i => nested[i]).OrderBy(a => a));
			Assert.Equal(0, newModule.Metadata.GetNestedClassRidList(withoutNestedTypes.Rid).Count);
		}

		// A row of a table that can't have custom debug info has none
		[Fact]
		public void ARowOfATableThatCanNotHaveCustomDebugInfoHasNone() =>
			Assert.Equal(0, Metadata.GetCustomDebugInformationRidList(Table.FieldPtr, 1).Count);

		// The owner of a member that doesn't exist is no type. The owners are found with a list that's created once.
		[Fact]
		public void TheOwnerOfAMemberThatDoesNotExistIsNoType() {
			var type = module.Find("Features.Code", isReflectionName: true)!;
			var field = type.Fields[0];
			var method = type.Methods[0];

			Assert.Equal(type.Rid, Metadata.GetOwnerTypeOfField(field.Rid));
			Assert.Equal(type.Rid, Metadata.GetOwnerTypeOfField(field.Rid));
			Assert.Equal(type.Rid, Metadata.GetOwnerTypeOfMethod(method.Rid));
			Assert.Equal(type.Rid, Metadata.GetOwnerTypeOfMethod(method.Rid));
			// Rid 0 is no row: it was an OverflowException in a checked build
			foreach (var getOwner in new Func<uint, uint>[] {
				Metadata.GetOwnerTypeOfField, Metadata.GetOwnerTypeOfMethod, Metadata.GetOwnerTypeOfEvent, Metadata.GetOwnerTypeOfProperty,
				Metadata.GetOwnerOfGenericParam, Metadata.GetOwnerOfGenericParamConstraint, Metadata.GetOwnerOfParam,
			})
				Assert.Equal(0U, getOwner(0));
			Assert.Equal(0U, Metadata.GetOwnerTypeOfField(0xFFFFFF));
			Assert.Equal(0U, Metadata.GetOwnerTypeOfMethod(0xFFFFFF));
			Assert.Equal(0U, Metadata.GetOwnerTypeOfEvent(0xFFFFFF));
			Assert.Equal(0U, Metadata.GetOwnerTypeOfProperty(0xFFFFFF));
			var withEvent = module.GetTypes().First(a => a.Events.Count > 0);
			var withProperty = module.GetTypes().First(a => a.Properties.Count > 0);
			Assert.Equal(withEvent.Rid, Metadata.GetOwnerTypeOfEvent(withEvent.Events[0].Rid));
			Assert.Equal(withEvent.Rid, Metadata.GetOwnerTypeOfEvent(withEvent.Events[0].Rid));
			Assert.Equal(withProperty.Rid, Metadata.GetOwnerTypeOfProperty(withProperty.Properties[0].Rid));
			Assert.Equal(withProperty.Rid, Metadata.GetOwnerTypeOfProperty(withProperty.Properties[0].Rid));
		}

		// The owner of a parameter, a generic parameter or a constraint is found, a row that doesn't exist has no owner
		[Fact]
		public void TheOwnerOfAParameterOrAGenericParameterThatDoesNotExistIsNoRow() {
			using var module = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);
			var metadata = module.Metadata;
			var method = module.GetTypes().SelectMany(a => a.Methods).First(a => a.ParamDefs.Count > 0);
			var constraint = module.GetTypes().SelectMany(a => a.GenericParameters).First(a => a.GenericParamConstraints.Count > 0);
			var owner = (TypeDef)constraint.Owner!;

			Assert.Equal(method.Rid, metadata.GetOwnerOfParam(method.ParamDefs[0].Rid));
			Assert.True(CodedToken.TypeOrMethodDef.Decode(metadata.GetOwnerOfGenericParam(constraint.Rid), out MDToken token));
			Assert.Equal(owner.MDToken, token);
			Assert.Equal(constraint.Rid, metadata.GetOwnerOfGenericParamConstraint(constraint.GenericParamConstraints[0].Rid));
			Assert.Equal(0U, metadata.GetOwnerOfParam(0xFFFFFF));
			Assert.Equal(0U, metadata.GetOwnerOfGenericParam(0xFFFFFF));
			Assert.Equal(0U, metadata.GetOwnerOfGenericParamConstraint(0xFFFFFF));
		}

		// Found by mutation testing: the row after the last row of a table has no owner either. It's the first row
		// number that isn't in the lists of the owners.
		[Fact]
		public void TheRowAfterTheLastOneHasNoOwner() {
			using var module = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);
			var metadata = (MetadataBase)module.Metadata;
			var tables = metadata.TablesStream;

			Assert.Equal(0U, metadata.GetOwnerTypeOfField(tables.FieldTable.Rows + 1));
			Assert.Equal(0U, metadata.GetOwnerTypeOfMethod(tables.MethodTable.Rows + 1));
			Assert.Equal(0U, metadata.GetOwnerTypeOfEvent(tables.EventTable.Rows + 1));
			Assert.Equal(0U, metadata.GetOwnerTypeOfProperty(tables.PropertyTable.Rows + 1));
			Assert.Equal(0U, metadata.GetOwnerOfParam(tables.ParamTable.Rows + 1));
			Assert.Equal(0U, metadata.GetOwnerOfGenericParam(tables.GenericParamTable.Rows + 1));
			Assert.Equal(0U, metadata.GetOwnerOfGenericParamConstraint(tables.GenericParamConstraintTable.Rows + 1));
			// The last generic parameter is a parameter of its owner, the row after it isn't
			Assert.True(metadata.TryGetGenericParamIndex(tables.GenericParamTable.Rows, out _));
			Assert.False(metadata.TryGetGenericParamIndex(tables.GenericParamTable.Rows + 1, out ushort index));
			Assert.Equal(0, index);
		}

		// Found by mutation testing: the metadata can be disposed more than once, and a table of disposed metadata
		// has no rows that could be read
		[Fact]
		public void DisposedMetadataHasNoRowsAndCanBeDisposedAgain() {
			var metadata = MetadataFactory.CreateMetadata(new dnlib.PE.PEImage(Fixtures.Fixtures.Features.Image));
			var typeDefTable = metadata.TablesStream.TypeDefTable;
			Assert.True(typeDefTable.IsValidRID(1));

			metadata.Dispose();

			Assert.Equal(0U, typeDefTable.Rows);
			Assert.False(typeDefTable.IsValidRID(1));
			metadata.Dispose();
		}

		[Fact]
		public void TheMetadataHasTheValuesOfItsHeaders() {
			Assert.Equal(((uint)Metadata.MetadataHeader.MajorVersion << 16) | Metadata.MetadataHeader.MinorVersion, Metadata.Version);
			Assert.False(Metadata.IsStandalonePortablePdb);
			Assert.Same(Metadata.ImageCor20Header, Metadata.ImageCor20Header);
			Assert.NotEqual((RVA)0, Metadata.ImageCor20Header.Metadata.VirtualAddress);
		}

		// The forms of encoding and decoding a coded token
		[Fact]
		public void CodedTokensAreEncodedAndDecoded() {
			var token = new MDToken(Table.TypeRef, 5);
			var coded = CodedToken.TypeDefOrRef;

			Assert.Equal((5U << 2) | 1, coded.Encode(token));
			Assert.Equal((5U << 2) | 1, coded.Encode(token.Raw));
			Assert.Equal(token.Raw, coded.Decode((5U << 2) | 1));
			// A table that the coded token can't have
			Assert.False(coded.Encode(new MDToken(Table.Field, 1).Raw, out uint invalid));
			Assert.Equal(uint.MaxValue, invalid);
			Assert.Equal(uint.MaxValue, coded.Encode(new MDToken(Table.Field, 1)));
		}

		// Fixed in this commit: CustomAttributeType has unused tags, and a Module token was encoded with one of them
		[Fact]
		public void ModuleTokenIsOnlyEncodedIfTheCodedTokenCanHaveIt() {
			var token = new MDToken(Table.Module, 1);

			Assert.False(CodedToken.CustomAttributeType.Encode(token, out uint invalid));
			Assert.Equal(uint.MaxValue, invalid);
			Assert.True(CodedToken.CustomAttributeType.Encode(new MDToken(Table.Method, 1), out uint method));
			Assert.Equal((1U << 3) | 2, method);
			Assert.True(CodedToken.ResolutionScope.Encode(token, out uint scope));
			Assert.Equal(1U << 2, scope);
			Assert.True(CodedToken.HasCustomAttribute.Encode(token, out uint owner));
			Assert.Equal((1U << 5) | 7, owner);
			Assert.True(CodedToken.HasCustomDebugInformation.Encode(token, out owner));
			Assert.Equal((1U << 5) | 7, owner);
		}

		// A column can be created with its offset and size, and reads and writes values of its size
		[Theory, InlineData(1), InlineData(2), InlineData(4)]
		public void AColumnReadsAndWritesValuesOfItsSize(byte size) {
			var column = new ColumnInfo(0, "Column", ColumnSize.UInt32, 0, size);
			var stream = new System.IO.MemoryStream();

			column.Write(new DataWriter(stream), 0x12345678U & (uint)((1UL << (size * 8)) - 1));

			Assert.Equal(size, stream.Length);
			var reader = dnlib.IO.ByteArrayDataReaderFactory.CreateReader(stream.ToArray());
			Assert.Equal(0x12345678U & (uint)((1UL << (size * 8)) - 1), column.Read(ref reader));
			Assert.Equal("Column", column.Name);
		}

		[Fact]
		public void AStreamHasValidOffsets() {
			var blob = Metadata.BlobStream;

			Assert.True(blob.IsValidOffset(0, 0));
			Assert.True(blob.IsValidOffset(1, 1));
			Assert.False(blob.IsValidOffset(blob.StreamLength, 1));
			Assert.True(Metadata.GuidStream.IsValidIndex(1));
			Assert.False(Metadata.GuidStream.IsValidIndex(0x10000001));
			Assert.False(blob.TryCreateReader(uint.MaxValue, out _));
		}

		// A column can only be 1, 2 or 4 bytes
		[Fact]
		public void AColumnWithAnotherSizeCanNotBeReadOrWritten() {
			var column = new ColumnInfo(0, "Column", ColumnSize.UInt32, 0, 3);
			var reader = dnlib.IO.ByteArrayDataReaderFactory.CreateReader(new byte[4]);
			Assert.Throws<System.InvalidOperationException>(() => column.Read(ref reader));
			Assert.Throws<System.InvalidOperationException>(() => column.Write(new DataWriter(new System.IO.MemoryStream()), 0));
		}

		// The size of a column that has a row number or a heap offset depends on the number of rows or the heap's size
		[Fact]
		public void TheColumnSizesDependOnTheRowCountsAndHeapSizes() {
			var sizes = new DotNetTableSizes();
			var tables = sizes.CreateTables(2, 0);
			var nestedClass = tables[(int)Table.NestedClass];
			var typeDef = tables[(int)Table.TypeDef];
			var smallRows = new uint[64];

			sizes.InitializeSizes(false, false, false, smallRows, smallRows);
			Assert.Equal(4, nestedClass.RowSize);
			Assert.Equal(2, typeDef.Columns[1].Size);

			var bigRows = new uint[64];
			bigRows[(int)Table.TypeDef] = 0x10000;
			sizes.InitializeSizes(true, false, false, bigRows, bigRows);
			Assert.Equal(8, nestedClass.RowSize);
			// Name is a #Strings offset
			Assert.Equal(4, typeDef.Columns[1].Size);
		}

		// Found by mutation testing: there are two lists of row counts. The tables of a module get their column sizes
		// from the first one, the debug tables (the tables of a portable PDB) from the second one: a PDB file has
		// no rows in the tables of the module, but its debug tables have columns with rows of the module's tables.
		[Fact]
		public void TheTablesOfAModuleAndTheDebugTablesHaveTheirOwnRowCounts() {
			var sizes = new DotNetTableSizes();
			var tables = sizes.CreateTables(2, 0);
			var methodListOfTypeDef = tables[(int)Table.TypeDef].Columns[5];
			var methodOfLocalScope = tables[(int)Table.LocalScope].Columns[0];
			var noRows = new uint[64];
			var manyMethods = new uint[64];
			manyMethods[(int)Table.Method] = 0x10000;

			sizes.InitializeSizes(false, false, false, systemRowCounts: noRows, debugRowCounts: manyMethods);
			Assert.Equal(2, methodListOfTypeDef.Size);
			Assert.Equal(4, methodOfLocalScope.Size);

			sizes.InitializeSizes(false, false, false, systemRowCounts: manyMethods, debugRowCounts: noRows);
			Assert.Equal(4, methodListOfTypeDef.Size);
			Assert.Equal(2, methodOfLocalScope.Size);
		}

		// Found by mutation testing: the list of row counts can have fewer elements than there are tables (eg. no
		// debug tables). The tables that aren't in the list have no rows.
		[Fact]
		public void ATableThatIsNotInTheListOfRowCountsHasNoRows() {
			var expectedSizes = new DotNetTableSizes();
			var expected = expectedSizes.CreateTables(2, 0);
			expectedSizes.InitializeSizes(false, false, false, new uint[64], new uint[64]);

			for (int count = 0; count < 64; count++) {
				var sizes = new DotNetTableSizes();
				var tables = sizes.CreateTables(2, 0);
				sizes.InitializeSizes(false, false, false, new uint[count], new uint[count]);
				Assert.Equal(expected.Select(a => a.RowSize), tables.Select(a => a.RowSize));
			}
		}

		// Found by mutation testing: version 1.1 of the tables (a beta version of .NET Framework 2.0) is the only
		// one whose GenericParam table has a Kind column
		[Fact]
		public void GenericParamHasAKindColumnOnlyInVersion1_1OfTheTables() {
			var table = new DotNetTableSizes().CreateTables(1, 1)[(int)Table.GenericParam];
			Assert.Equal("GenericParam", table.Name);
			Assert.Equal(Table.GenericParam, table.Table);
			Assert.Equal(new[] { "Number", "Flags", "Owner", "Name", "Kind" }, table.Columns.Select(a => a.Name));

			foreach (var version in new byte[][] { [1, 0], [2, 0], [2, 1] }) {
				table = new DotNetTableSizes().CreateTables(version[0], version[1])[(int)Table.GenericParam];
				Assert.Equal("GenericParam", table.Name);
				Assert.Equal(new[] { "Number", "Flags", "Owner", "Name" }, table.Columns.Select(a => a.Name));
			}
		}

		// Found by mutation testing: the three table numbers between the tables of a module and the debug tables
		// are no tables. They have no name and no columns.
		[Fact]
		public void TheTableNumbersThatAreNotUsedHaveNoNameAndNoColumns() {
			var tables = new DotNetTableSizes().CreateTables(2, 0);
			foreach (int number in new[] { 0x2D, 0x2E, 0x2F }) {
				Assert.Equal((Table)number, tables[number].Table);
				Assert.Equal(string.Empty, tables[number].Name);
				Assert.Empty(tables[number].Columns);
			}
		}

		// A table's row size can be given to the constructor
		[Fact]
		public void ATableInfoHasTheRowSizeOfTheConstructor() {
			var columns = new[] { new ColumnInfo(0, "A", ColumnSize.UInt16, 0, 2) };
			var info = new TableInfo(Table.Module, "MyTable", columns, 6);
			Assert.Equal(6, info.RowSize);
			Assert.Equal("MyTable", info.Name);
			Assert.Same(columns, info.Columns);
			Assert.Equal(Table.Module, info.Table);
		}

		// The headers and the tables stream can be read with their public constructors, like dnlib reads them
		[Fact]
		public void TheMetadataHeadersCanBeReadWithTheirConstructors() {
			var peImage = module.Metadata.PEImage;
			uint mdOffset = (uint)peImage.ToFileOffset(module.Metadata.ImageCor20Header.Metadata.VirtualAddress);
			var reader = peImage.CreateReader(module.Metadata.ImageCor20Header.Metadata.VirtualAddress);
			var header = new dnlib.DotNet.MD.MetadataHeader(ref reader, verify: true);
			Assert.Equal(Metadata.MetadataHeader.VersionString, header.VersionString);
			Assert.Equal(Metadata.MetadataHeader.StreamHeaders.Select(a => a.Name), header.StreamHeaders.Select(a => a.Name));

			var tablesHeader = Metadata.TablesStream.StreamHeader!;
			reader.Position = (uint)tablesHeader.StartOffset - mdOffset;
			var streamHeader = new StreamHeader(ref reader, verify: true);
			Assert.Equal("#~", streamHeader.Name);
			Assert.Equal(tablesHeader.Offset, streamHeader.Offset);

			using var tables = new TablesStream(peImage.DataReaderFactory, mdOffset, streamHeader);
			tables.Initialize(null);
			Assert.Equal(Metadata.TablesStream.TypeDefTable.Rows, tables.TypeDefTable.Rows);
			Assert.Throws<System.Exception>(() => tables.Initialize(null));
		}

		// The metadata can be created without checking the PE file
		[Fact]
		public void MetadataCanBeCreatedWithoutVerifyingThePEFile() {
			using (var md = MetadataFactory.CreateMetadata(new dnlib.PE.PEImage(Fixtures.Fixtures.Features.Image), verify: false))
				Assert.Equal(Metadata.TablesStream.MethodTable.Rows, md.TablesStream.MethodTable.Rows);
			using (var md = MetadataFactory.CreateMetadata(new dnlib.PE.PEImage(Fixtures.Fixtures.Features.Image), CLRRuntimeReaderKind.Mono, verify: false))
				Assert.Equal(Metadata.TablesStream.MethodTable.Rows, md.TablesStream.MethodTable.Rows);
		}

		// A stream that was created without data has no name and no data
		[Fact]
		public void AStreamWithoutDataIsEmpty() {
			using var stream = new CustomDotNetStream();
			Assert.Equal(string.Empty, stream.Name);
			Assert.Null(stream.StreamHeader);
			Assert.Equal(0U, stream.StreamLength);
			Assert.True(stream.IsValidIndex(0));
			Assert.False(stream.IsValidIndex(1));
		}
	}
}
