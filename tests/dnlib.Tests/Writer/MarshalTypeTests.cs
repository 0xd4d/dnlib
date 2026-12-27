// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// A field or parameter can say how it's passed to native code (<c>[MarshalAs]</c> in C#): a native type, and
	/// for some native types a few more values that are all optional (the size of an array, the type of its
	/// elements, ...). dnlib has a <see cref="MarshalType"/> class for every native type with such values. The
	/// tests write a field with a marshal type, read it again, and ask the runtime what it reads.
	/// </summary>
	public class MarshalTypeTests {
		// Marshal types with every combination of optional values that can be stored: a value can only be
		// there if all values before it are there. The text is what ToString() returns.
		public static TheoryData<MarshalType, string> MarshalTypes() {
			var data = new TheoryData<MarshalType, string> {
				{ new MarshalType(NativeType.Boolean), "Boolean" },
				{ new MarshalType(NativeType.LPWStr), "LPWStr" },
				{ new FixedSysStringMarshalType(), "FixedSysString (<no size>)" },
				{ new FixedSysStringMarshalType(16), "FixedSysString (16)" },
				{ new SafeArrayMarshalType(), "SafeArray (NotInitialized)" },
				{ new SafeArrayMarshalType(VariantType.I4), "SafeArray (I4)" },
				{ new FixedArrayMarshalType(), "FixedArray (0, NotInitialized)" },
				{ new FixedArrayMarshalType(4), "FixedArray (4, NotInitialized)" },
				{ new FixedArrayMarshalType(4, NativeType.I2), "FixedArray (4, I2)" },
				{ new ArrayMarshalType(), "Array (NotInitialized, -1, -1, -1)" },
				{ new ArrayMarshalType(NativeType.I4), "Array (I4, -1, -1, -1)" },
				{ new ArrayMarshalType(NativeType.I4, 2), "Array (I4, 2, -1, -1)" },
				{ new ArrayMarshalType(NativeType.I4, 2, 10), "Array (I4, 2, 10, -1)" },
				{ new ArrayMarshalType(NativeType.I4, 2, 10, 1), "Array (I4, 2, 10, 1)" },
				// The marshaler is a class: the runtime loads it, so it must exist
				{
					new CustomMarshalType("guid", "native type", typeof(Uri).AssemblyQualifiedName, null, "cookie"),
					"CustomMarshaler (guid, native type, " + typeof(Uri).AssemblyQualifiedName + ", cookie)"
				},
				{ new InterfaceMarshalType(NativeType.IUnknown), "IUnknown (-1)" },
				{ new InterfaceMarshalType(NativeType.IDispatch, 3), "IDispatch (3)" },
				{ new InterfaceMarshalType(NativeType.IntF, 1), "IntF (1)" },
				// Bytes that are written as they are. These can't be read: a string with a size that ends too early.
				{ new RawMarshalType([(byte)NativeType.FixedSysString, 0xFF]), "RawBlob" }
			};
			return data;
		}

		[Theory]
		[MemberData(nameof(MarshalTypes))]
		public void MarshalTypeIsWrittenAndReadWithAllItsValues(MarshalType marshalType, string text) {
			Assert.Equal(text, marshalType.ToString());
			var created = new CreatedModule();
			created.AddField("Field", created.Module.CorLibTypes.Object).MarshalType = marshalType;

			var image = created.Write();

			using var module = ModuleDefMD.Load(image);
			var field = CreatedModule.GetType(module).FindField("Field")!;
			Assert.True(field.HasMarshalType);
			var read = field.MarshalType;
			if (marshalType is RawMarshalType raw) {
				// The reader keeps bytes that it can't read
				Assert.Equal(raw.Data, Assert.IsType<RawMarshalType>(read).Data);
			}
			else if (marshalType is CustomMarshalType) {
				// The name of the marshaler class is read as a type
				var custom = Assert.IsType<CustomMarshalType>(read);
				Assert.Equal("guid", custom.Guid);
				Assert.Equal("native type", custom.NativeTypeName);
				Assert.Equal("cookie", custom.Cookie);
				Assert.Equal("System.Uri", custom.CustomMarshaler!.FullName);
				Assert.Equal(typeof(Uri).Assembly.GetName().Name, custom.CustomMarshaler.DefinitionAssembly!.Name);
			}
			else {
				Assert.Equal(marshalType.GetType(), read.GetType());
				Assert.Equal(text, read.ToString());
			}
		}

		// The user-defined type of a safe array and a custom marshaler can be types: their names are written
		[Fact]
		public void TypesOfASafeArrayAndOfACustomMarshalerAreWrittenAsTheirNames() {
			var created = new CreatedModule();
			var other = new AssemblyRefUser("Other", new Version(1, 2, 3, 4));
			created.AddField("SafeArray", created.Module.CorLibTypes.Object).MarshalType =
				new SafeArrayMarshalType(VariantType.Record, new TypeRefUser(created.Module, "Ns", "Record", other));
			created.AddField("Custom", created.Module.CorLibTypes.Object).MarshalType =
				new CustomMarshalType("guid", "native type", new TypeRefUser(created.Module, "Ns", "Marshaler", other), "cookie");

			using var module = created.WriteAndRead();
			var type = CreatedModule.GetType(module);
			var safeArray = Assert.IsType<SafeArrayMarshalType>(type.FindField("SafeArray")!.MarshalType);
			Assert.Equal(VariantType.Record, safeArray.VariantType);
			Assert.Equal("Ns.Record", safeArray.UserDefinedSubType!.FullName);
			Assert.Equal("Other, Version=1.2.3.4, Culture=neutral, PublicKeyToken=null", safeArray.UserDefinedSubType.DefinitionAssembly!.FullName);
			var custom = Assert.IsType<CustomMarshalType>(type.FindField("Custom")!.MarshalType);
			Assert.Equal("Ns.Marshaler", custom.CustomMarshaler!.FullName);
			Assert.Equal("Other", custom.CustomMarshaler.DefinitionAssembly!.Name);
			Assert.Equal("cookie", custom.Cookie);
		}

		// The strings of a custom marshaler can't be null: it's an error, and an empty string is written
		[Fact]
		public void NullStringsOfACustomMarshalerAreAnError() {
			var module = new CreatedModule().Module;
			var errors = new List<string>();

			var blob = MarshalBlobWriter.Write(module, new CustomMarshalType(null, null, (UTF8String?)null, null, null), new ErrorList(errors));

			Assert.Equal(4, errors.Count(a => a == "UTF8String is null"));
			Assert.Equal(new byte[] { (byte)NativeType.CustomMarshaler, 0, 0, 0, 0 }, blob);
		}

		// A value of a marshal type can only be there if the values before it are there: a safe array with a type
		// but without a variant type is an error, the type isn't written
		[Fact]
		public void SafeArrayWithATypeButWithoutAVariantTypeIsAnError() {
			var module = new CreatedModule().Module;
			var errors = new List<string>();

			var blob = MarshalBlobWriter.Write(module, new SafeArrayMarshalType(VariantType.NotInitialized, module.CorLibTypes.String.TypeDefOrRef), new ErrorList(errors));

			Assert.Equal(new[] { "MarshalType field UserDefinedSubType is valid even though a previous field was invalid." }, errors);
			Assert.Equal(new byte[] { (byte)NativeType.SafeArray }, blob);
		}

		// Fixed in this commit: the name of a safe array's user-defined type was lost if it couldn't be parsed. It's
		// kept as a string (like the name of a custom marshaler) and is written again.
		[Theory]
		[InlineData("Bad[")]
		[InlineData("")]
		public void NameOfASafeArraysTypeThatCannotBeParsedIsWrittenAgain(string name) {
			var module = new CreatedModule().Module;
			var errors = new List<string>();
			var blob = new byte[] { (byte)NativeType.SafeArray, (byte)VariantType.Record, (byte)name.Length }.Concat(Encoding.UTF8.GetBytes(name)).ToArray();

			var safeArray = Assert.IsType<SafeArrayMarshalType>(MarshalBlobReader.Read(module, blob));

			Assert.Null(safeArray.UserDefinedSubType);
			Assert.Equal(name, safeArray.UserDefinedSubTypeName);
			Assert.Equal($"SafeArray (Record, {name})", safeArray.ToString());
			Assert.Equal(blob, MarshalBlobWriter.Write(module, safeArray, new ErrorList(errors)));
			Assert.Empty(errors);

			// The type is used if there is one
			safeArray.UserDefinedSubType = new TypeRefUser(module, "Ns", "Record", new AssemblyRefUser("Other"));
			var read = Assert.IsType<SafeArrayMarshalType>(MarshalBlobReader.Read(module, MarshalBlobWriter.Write(module, safeArray, new ErrorList(errors))));
			Assert.Equal("Ns.Record", read.UserDefinedSubType!.FullName);
			// The name isn't needed: without the type, nothing would be written
			Assert.Null(read.UserDefinedSubTypeName);
			Assert.Empty(errors);
		}

		// Found by mutation testing: the limit of a native type wasn't tested. It's a byte: 0xFF is written without
		// an error, a bigger value is an error and only its low byte is written.
		[Theory]
		[InlineData(0xFFU, (byte)0xFF, null)]
		[InlineData(0x100U, (byte)0x00, "Invalid MarshalType.NativeType")]
		public void NativeTypeIsAByte(uint nativeType, byte expected, string? expectedError) {
			var module = new CreatedModule().Module;
			var errors = new List<string>();

			var blob = MarshalBlobWriter.Write(module, new MarshalType((NativeType)nativeType), new ErrorList(errors));

			Assert.Equal(new[] { expected }, blob);
			if (expectedError is null)
				Assert.Empty(errors);
			else
				Assert.Equal(new[] { expectedError }, errors);
		}

		// Found by mutation testing: the error of every value that's there after a value that isn't there wasn't
		// checked. Every such value is an error that names it, and nothing is written after the missing value.
		[Fact]
		public void EveryValueAfterAMissingValueIsAnError() {
			var module = new CreatedModule().Module;
			static string Error(string field) => $"MarshalType field {field} is valid even though a previous field was invalid.";
			var errors = new List<string>();

			var blob = MarshalBlobWriter.Write(module, new SafeArrayMarshalType { UserDefinedSubTypeName = "Ns.Record" }, new ErrorList(errors));
			Assert.Equal(new[] { Error("UserDefinedSubTypeName") }, errors);
			Assert.Equal(new byte[] { (byte)NativeType.SafeArray }, blob);

			errors.Clear();
			blob = MarshalBlobWriter.Write(module, new FixedArrayMarshalType(-1, NativeType.I4), new ErrorList(errors));
			Assert.Equal(new[] { Error("ElementType") }, errors);
			Assert.Equal(new byte[] { (byte)NativeType.FixedArray }, blob);

			errors.Clear();
			blob = MarshalBlobWriter.Write(module, new ArrayMarshalType(NativeType.NotInitialized, 1, 2, 3), new ErrorList(errors));
			Assert.Equal(new[] { Error("ParamNumber"), Error("Size"), Error("Flags") }, errors);
			Assert.Equal(new byte[] { (byte)NativeType.Array }, blob);
		}

		// It has a reflection name, but the runtime can't find a type by that name
		[Fact]
		public void SafeArrayOfFunctionPointersIsAnError() {
			var module = new CreatedModule().Module;
			var errors = new List<string>();

			MarshalBlobWriter.Write(module, new SafeArrayMarshalType(VariantType.Record,
				new TypeSpecUser(new SZArraySig(new FnPtrSig(MethodSig.CreateStatic(module.CorLibTypes.Void))))), new ErrorList(errors));

			Assert.Equal(new[] { "Marshal type: UserDefinedSubType has a null value or is too deeply nested" }, errors);
		}

		// Found by mutation testing: a safe array's type whose name can't be written wasn't tested
		[Fact]
		public void SafeArrayTypeNestedTooDeeplyIsAnError() {
			var module = new CreatedModule().Module;
			TypeSig deep = module.CorLibTypes.Int32;
			for (int i = 0; i < 200; i++)
				deep = new SZArraySig(deep);
			var errors = new List<string>();

			MarshalBlobWriter.Write(module, new SafeArrayMarshalType(VariantType.Record, new TypeSpecUser(deep)), new ErrorList(errors));

			Assert.Equal(new[] { "Marshal type: UserDefinedSubType has a null value or is too deeply nested" }, errors);
		}

		// Found by mutation testing: the default of OptimizeCustomAttributeSerializedTypeNames in MarshalBlobWriter
		// wasn't tested. By default, the name of a core library type (a custom marshaler) has its assembly.
		[Fact]
		public void CustomMarshalerOfTheCoreLibraryHasItsAssemblyByDefault() {
			var module = new CreatedModule().Module;
			var marshaler = module.CorLibTypes.GetTypeRef("System", "Object");
			var marshalType = new CustomMarshalType("guid", "native type", marshaler, "cookie");
			string coreLibrary = module.CorLibTypes.AssemblyRef.FullName;
			var errors = new List<string>();

			var byDefault = MarshalBlobWriter.Write(module, marshalType, new ErrorList(errors));
			var notOptimized = MarshalBlobWriter.Write(module, marshalType, new ErrorList(errors), false);
			var optimized = MarshalBlobWriter.Write(module, marshalType, new ErrorList(errors), true);

			Assert.Empty(errors);
			Assert.Equal(notOptimized, byDefault);
			Assert.Contains("System.Object, " + coreLibrary, Encoding.UTF8.GetString(byDefault), StringComparison.Ordinal);
			Assert.DoesNotContain("System.Object, ", Encoding.UTF8.GetString(optimized), StringComparison.Ordinal);
		}

		sealed class ErrorList : IWriterError {
			readonly List<string> errors;
			public ErrorList(List<string> errors) => this.errors = errors;
			public void Error(string message) => errors.Add(message);
		}

		// The runtime's reflection returns the marshalling info of a field as a MarshalAsAttribute. The numbers of
		// dnlib's NativeType are the numbers of UnmanagedType.
		[Theory]
		[MemberData(nameof(MarshalTypes))]
		public void RuntimeReadsTheWrittenNativeType(MarshalType marshalType, string text) {
			Assert.SkipUnless(TestRuntime.IsCoreClr, "Mono and .NET Framework read the marshalling info in other ways");
			Assert.SkipWhen(marshalType is RawMarshalType, "The bytes of this test aren't valid marshalling info");
			Assert.NotEmpty(text);
			var created = new CreatedModule();
			created.AddField("Field", created.Module.CorLibTypes.Object).MarshalType = marshalType;

			using var loaded = new LoadedAssembly(created.Write());
			var field = loaded.Assembly.GetType("Ns.Type")!.GetField("Field")!;
			MarshalAsAttribute attribute;
			try {
				attribute = (MarshalAsAttribute)field.GetCustomAttributes(typeof(MarshalAsAttribute), false).Single();
			}
			catch (BadImageFormatException) {
				// The runtime needs the size of a fixed size string: dnlib reads more than the runtime does
				Assert.False(((FixedSysStringMarshalType)marshalType).IsSizeValid);
				return;
			}

			Assert.Equal((int)marshalType.NativeType, (int)attribute.Value);
			switch (marshalType) {
			case FixedSysStringMarshalType fixedString when fixedString.IsSizeValid:
				Assert.Equal(fixedString.Size, attribute.SizeConst);
				break;
			case FixedArrayMarshalType fixedArray when fixedArray.IsSizeValid:
				Assert.Equal(fixedArray.Size, attribute.SizeConst);
				if (fixedArray.IsElementTypeValid)
					Assert.Equal((int)fixedArray.ElementType, (int)attribute.ArraySubType);
				break;
			case ArrayMarshalType array when array.IsElementTypeValid:
				Assert.Equal((int)array.ElementType, (int)attribute.ArraySubType);
				if (array.IsParamNumberValid)
					Assert.Equal(array.ParamNumber, attribute.SizeParamIndex);
				if (array.IsSizeValid)
					Assert.Equal(array.Size, attribute.SizeConst);
				break;
			case CustomMarshalType custom:
				Assert.Equal(custom.CustomMarshalerTypeName, attribute.MarshalType);
				Assert.Equal(custom.Cookie, attribute.MarshalCookie);
				break;
				// The values of a safe array and of an interface are only read by the runtime on Windows (COM)
			}
		}
	}
}
