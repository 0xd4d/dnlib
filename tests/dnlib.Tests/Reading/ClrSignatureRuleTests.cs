// dnlib: See LICENSE.txt for more info

using System.Globalization;
using System;
using System.Linq;
using System.Text.RegularExpressions;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Reading {
	/// <summary>
	/// Field signatures that a compiler doesn't write: array shapes with sizes, tokens of the wrong kind,
	/// element types that aren't types, bytes after the end. Every test writes the bytes of a signature to
	/// a file and reads the type of the field with dnlib and with the runtime that runs the tests. If the
	/// runtime reads a type, dnlib must read the same type. If it doesn't, dnlib reads what is there or has
	/// no type (the invalid type).
	/// </summary>
	public class ClrSignatureRuleTests {
		// Other.Method has the only row of the TypeSpec table (the type List<long>), Marker.Method is the last method
		const string Source = @"
public class Indexed {
	public int this[int a, string b] => 0;
}
public static class Other {
	public static System.Type Method() => typeof(System.Collections.Generic.List<long>);
	public static void Call() => Marker.Method(1, null);
}
public static class Marker {
	public static int Field;
	public static System.Collections.Generic.List<int> List;
	public static System.DateTime Date;
	public static System.Nullable<int> Nullable;
	public static void Method(int a, string b) { }
}
";
		static readonly byte[] baseImage = ClrReaderComparison.CreateBaseImage(Source);
		static readonly uint fieldRid, methodRid;
		static readonly string objectToken, listToken, dateTimeToken, markerToken, nullableToken;

		static ClrSignatureRuleTests() {
			using (var module = ModuleDefMD.Load(baseImage)) {
				var type = module.Find("Marker", isReflectionName: true)!;
				fieldRid = type.FindField("Field")!.Rid;
				methodRid = type.FindMethod("Method")!.Rid;
				objectToken = GetCodedToken(module.GetTypeRefs().Single(a => a.FullName == "System.Object"));
				listToken = GetCodedToken(module.GetTypeRefs().Single(a => a.Name == "List`1"));
				dateTimeToken = GetCodedToken(module.GetTypeRefs().Single(a => a.Name == "DateTime"));
				markerToken = GetCodedToken(type);
				nullableToken = GetCodedToken(module.GetTypeRefs().Single(a => a.Name == "Nullable`1"));
			}
		}

		// The token of a type in a signature: the row and (in the 2 low bits) the table. It's one byte here.
		static string GetCodedToken(ITypeDefOrRef type) {
			uint token = type.Rid << 2 | (type is TypeDef ? 0U : 1);
			Assert.True(token < 0x80);
			return token.ToString("X2", CultureInfo.InvariantCulture);
		}

		// The bytes as hex numbers. {Object}, {List}, {DateTime}, {Nullable} and {Marker} are the tokens of these types,
		// {TypeSpec} is the token of the first row of the TypeSpec table.
		static byte[] ParseSignature(string signature) =>
			signature.Replace("{Object}", objectToken).Replace("{List}", listToken).Replace("{DateTime}", dateTimeToken).Replace("{Marker}", markerToken).Replace("{Nullable}", nullableToken).Replace("{TypeSpec}", "06")
				.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(a => Convert.ToByte(a, 16)).ToArray();

		// Adds the signature to the end of the #Blob heap. The field or the method then has that signature.
		static byte[] CreateImage(string signature, Table table = Table.Field, int? blobLength = null) {
			var bytes = ParseSignature(signature);
			Assert.True(bytes.Length < 0x80);
			int heapLength = new MetadataBlock(baseImage).GetStream("#Blob").Data.Length;
			var patcher = new MetadataPatcher(baseImage);
			if (table == Table.Field)
				patcher.SetCell(Table.Field, fieldRid, "Signature", (uint)heapLength);
			else {
				// The method is the last one. It gets no rows of the Param table (the names of the parameters):
				// System.Reflection doesn't return the parameters if the rows aren't the ones of the signature.
				Assert.Equal(methodRid, patcher.GetRowCount(Table.Method));
				patcher.SetCell(Table.Method, methodRid, "Signature", (uint)heapLength);
				patcher.SetCell(Table.Method, methodRid, "ParamList", patcher.GetRowCount(Table.Param) + 1);
			}
			var block = new MetadataBlock(patcher.ToArray());
			block.RemoveStream(ClrReaderComparison.PaddingStreamName);
			var heap = block.GetStream("#Blob");
			heap.Data = heap.Data.Concat(new[] { (byte)(blobLength ?? bytes.Length) }).Concat(bytes).ToArray();
			return block.Write();
		}

		// "List`1[[System.Int32, mscorlib, Version=...]]" is "List`1[[System.Int32]]"
		static string WithoutAssemblyNames(string typeName) => Regex.Replace(typeName, @", [\w.]+, Version=[\d.]+, Culture=neutral, PublicKeyToken=\w+", "");

		static string ReadWithDnlib(byte[] image) {
			using (var module = ModuleDefMD.Load(image)) {
				var field = module.ResolveField(fieldRid)!;
				if (field.FieldSig.IsInvalid)
					return "no signature";
				var type = field.FieldSig.Type;
				// The reflection name of a function pointer doesn't show its signature
				if (type is FnPtrSig or VarZapSig)
					return type.FullName;
				return type is null || type.IsInvalid ? "no type" : WithoutAssemblyNames(type.ReflectionFullName);
			}
		}

		static string ReadWithTheRuntime(byte[] image) {
			try {
				using (var loaded = new LoadedAssembly(image)) {
					var field = loaded.Assembly.ManifestModule.ResolveField(new MDToken(Table.Field, fieldRid).ToInt32())!;
					var type = field.FieldType;
					// A function pointer has no full name
					return WithoutAssemblyNames(type.FullName ?? type.ToString());
				}
			}
			catch (Exception ex) {
				return "throws " + ex.GetType().Name;
			}
		}

		// The first byte of a field signature is 6
		[Theory]
		[InlineData("06 08", "System.Int32", "System.Int32")]
		// The calling convention byte
		[InlineData("26 08", "System.Int32", "throws BadImageFormatException")]
		[InlineData("86 08", "System.Int32", "throws BadImageFormatException")]
		[InlineData("16 08", "System.Int32", "throws BadImageFormatException")]
		[InlineData("00 08", "no signature", "throws COMException")]
		[InlineData("07 08", "no signature", "throws COMException")]
		[InlineData("06", "no signature", "throws COMException")]
		// Bytes after the type
		[InlineData("06 08 0E", "System.Int32", "System.Int32")]
		// Simple types
		[InlineData("06 01", "System.Void", "throws COMException")]
		[InlineData("06 0E", "System.String", "System.String")]
		[InlineData("06 16", "System.TypedReference", "System.TypedReference")]
		[InlineData("06 18", "System.IntPtr", "System.IntPtr")]
		[InlineData("06 1C", "System.Object", "System.Object")]
		// Bytes that aren't a type
		[InlineData("06 00", "no type", "throws COMException")]
		[InlineData("06 17", "no signature", "throws COMException")]
		[InlineData("06 1A", "no type", "throws COMException")]
		[InlineData("06 21", "no signature", "throws COMException")]
		[InlineData("06 41", "no signature", "throws COMException")]
		// A sentinel (41): dnlib ignores one before a type, the runtime doesn't read a field signature that has one
		[InlineData("06 41 08", "System.Int32", "throws COMException")]
		[InlineData("06 1D 41 08", "System.Int32[]", "throws COMException")]
		[InlineData("06 0F 41 08", "System.Int32*", "throws COMException")]
		[InlineData("06 41 1D 08", "System.Int32[]", "throws COMException")]
		[InlineData("06 15 12 {List} 01 41 08", "System.Collections.Generic.List`1[[System.Int32]]", "throws COMException")]
		[InlineData("06 41 15 12 {List} 01 08", "System.Collections.Generic.List`1[[System.Int32]]", "throws COMException")]
		[InlineData("06 15 41 12 {List} 01 08", "no type", "throws COMException")]
		[InlineData("06 FF", "no type", "throws COMException")]
		// Pointers, references, arrays
		[InlineData("06 0F 08", "System.Int32*", "System.Int32*")]
		[InlineData("06 0F 01", "System.Void*", "System.Void*")]
		[InlineData("06 0F 0F 08", "System.Int32**", "System.Int32**")]
		[InlineData("06 10 08", "System.Int32&", "throws TypeLoadException")]
		[InlineData("06 1D 08", "System.Int32[]", "System.Int32[]")]
		[InlineData("06 1D 1D 08", "System.Int32[][]", "System.Int32[][]")]
		[InlineData("06 1D 01", "System.Void[]", "throws COMException")]
		[InlineData("06 1D 10 08", "System.Int32&[]", "throws TypeLoadException")]
		[InlineData("06 45 08", "System.Int32", "throws TypeLoadException")]
		// Arrays with a shape: the rank, the number of sizes and the sizes, the number of lower bounds and
		// the lower bounds
		[InlineData("06 14 08 01 00 00", "System.Int32[*]", "System.Int32[*]")]
		[InlineData("06 14 08 02 00 00", "System.Int32[,]", "System.Int32[,]")]
		[InlineData("06 14 08 02 02 03 04 02 00 00", "System.Int32[,]", "System.Int32[,]")]
		[InlineData("06 14 08 02 01 05 01 02", "System.Int32[,]", "System.Int32[,]")]
		[InlineData("06 14 08 01 02 05 06 00", "System.Int32[*]", "System.Int32[*]")]
		[InlineData("06 14 08 01 00 02 01 01", "System.Int32[*]", "System.Int32[*]")]
		[InlineData("06 14 08 00 00 00", "System.Int32[<RANK0>]", "throws BadImageFormatException")]
		[InlineData("06 14 08 20 00 00", "System.Int32[,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,]", "System.Int32[,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,]")]
		[InlineData("06 14 08 21 00 00", "System.Int32[,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,]", "throws TypeLoadException")]
		[InlineData("06 14 08 02 00", "System.Int32[,]", "throws COMException")]
		[InlineData("06 14 08 02", "System.Int32[,]", "throws COMException")]
		// Classes and value types
		[InlineData("06 12 {Object}", "System.Object", "System.Object")]
		[InlineData("06 11 {Object}", "System.Object", "throws TypeLoadException")]
		[InlineData("06 11 {DateTime}", "System.DateTime", "System.DateTime")]
		[InlineData("06 12 {DateTime}", "System.DateTime", "throws TypeLoadException")]
		[InlineData("06 12 {Marker}", "Marker", "Marker")]
		[InlineData("06 12 00", "<<<NULL>>>", "throws COMException")]
		[InlineData("06 12 03", "<<<NULL>>>", "throws COMException")]
		[InlineData("06 12 02", "<<<NULL>>>", "throws COMException")]
		[InlineData("06 12 7D", "<<<NULL>>>", "throws COMException")]
		[InlineData("06 12 80 {Object}", "System.Object", "System.Object")]
		[InlineData("06 12", "<<<NULL>>>", "throws COMException")]
		// Modifiers
		[InlineData("06 20 {Object} 08", "System.Int32", "System.Int32")]
		[InlineData("06 1F {Object} 08", "System.Int32", "System.Int32")]
		[InlineData("06 20 {Object} 1F {DateTime} 08", "System.Int32", "System.Int32")]
		[InlineData("06 1D 20 {Object} 08", "System.Int32[]", "System.Int32[]")]
		[InlineData("06 20 00 08", "System.Int32", "throws COMException")]
		// Generic types: the type, the number of arguments and the arguments
		[InlineData("06 15 12 {List} 01 08", "System.Collections.Generic.List`1[[System.Int32]]", "System.Collections.Generic.List`1[[System.Int32]]")]
		[InlineData("06 15 11 {List} 01 08", "System.Collections.Generic.List`1[[System.Int32]]", "throws TypeLoadException")]
		[InlineData("06 15 12 {List} 01 15 12 {List} 01 0E", "System.Collections.Generic.List`1[[System.Collections.Generic.List`1[[System.String]]]]", "System.Collections.Generic.List`1[[System.Collections.Generic.List`1[[System.String]]]]")]
		[InlineData("06 15 12 {List} 00", "System.Collections.Generic.List`1[]", "throws TypeLoadException")]
		[InlineData("06 15 12 {List} 02 08 08", "System.Collections.Generic.List`1[[System.Int32],[System.Int32]]", "throws TypeLoadException")]
		[InlineData("06 15 12 {Object} 01 08", "System.Object[[System.Int32]]", "throws TypeLoadException")]
		[InlineData("06 15 08 01 08", "no type", "throws BadImageFormatException")]
		[InlineData("06 15 12 {List} 01 01", "System.Collections.Generic.List`1[[System.Void]]", "throws COMException")]
		[InlineData("06 15 12 {List} 01 0F 08", "System.Collections.Generic.List`1[[System.Int32*]]", "throws TypeLoadException")]
		[InlineData("06 15 12 {List} 01 10 08", "System.Collections.Generic.List`1[[System.Int32&]]", "throws TypeLoadException")]
		// Generic parameters: the type has none
		[InlineData("06 13 00", "", "throws TypeLoadException")]
		[InlineData("06 1E 00", "", "throws TypeLoadException")]
		// Function pointers: a method signature follows
		[InlineData("06 1B 00 00 01", "System.Void ()", "System.Void()")]
		[InlineData("06 1B 00 01 08 0E", "System.Int32 (System.String)", "System.Int32(System.String)")]
		[InlineData("06 1B 06 08", "<<<NULL>>>", "throws COMException")]
		// The runtime's own element types (see the method signatures below): not in a field signature
		[InlineData("06 3D 05", "VALUETYPESystem.Byte", "throws COMException")]
		[InlineData("06 3E", "System.__Canon", "throws COMException")]
		[InlineData("06 3B 01", "GenericParam(1)", "throws COMException")]
		// Fixed in this commit: a function pointer whose signature has the calling convention of a property (8)
		// or of a generic method instantiation (A) had no method signature, and with A the bytes after it
		// were read as something else. The runtime reads a method signature whatever the calling convention is.
		[InlineData("06 1B 08 00 01", "System.Void ()", "System.Void()")]
		[InlineData("06 1B 28 00 01", "System.Void ()", "System.Void()")]
		[InlineData("06 1B 08 01 08 0E", "System.Int32 (System.String)", "System.Int32(System.String)")]
		[InlineData("06 1B 0A 00 01", "System.Void ()", "System.Void()")]
		[InlineData("06 1B 05 00 01", "System.Void ()", "System.Void(...)")]
		[InlineData("06 1B 09 00 01", "System.Void ()", "System.Void()")]
		[InlineData("06 1B 0B 00 01", "System.Void ()", "System.Void()")]
		[InlineData("06 1B 0C 00 01", "System.Void ()", "System.Void()")]
		// Changed in this commit: dnlib also reads a method signature if the calling convention is LocalSig (7) or
		// 0x0D-0x0F. The runtime doesn't load such a field type, but it reads the same function pointer in a method's
		// signature (see MethodSignature below).
		[InlineData("06 1B 07 00 01", "System.Void ()", "throws TypeLoadException")]
		[InlineData("06 1B 07 01 08", "no signature", "throws COMException")]
		[InlineData("06 1B 06 01", "<<<NULL>>>", "throws COMException")]
		[InlineData("06 1B 0D 00 01", "System.Void ()", "throws COMException")]
		[InlineData("06 1B 0E 00 01", "System.Void ()", "throws COMException")]
		[InlineData("06 1B 0F 00 01", "System.Void ()", "throws COMException")]
		public void FieldType(string signature, string expectedDnlib, string expectedRuntime) {
			var image = CreateImage(signature);

			ClrReaderComparison.AssertRead(expectedDnlib, ReadWithDnlib(image), expectedRuntime, () => ReadWithTheRuntime(image));
		}

		// "return type(parameter type,parameter type)"
		static string ReadMethodWithDnlib(byte[] image) {
			using (var module = ModuleDefMD.Load(image)) {
				var sig = module.ResolveMethod(methodRid)!.MethodSig;
				if (sig.IsInvalid)
					return "no signature";
				// A generic parameter that doesn't exist has no reflection name: "!!0" is its dnlib name
				string Name(TypeSig? type) => type is null || type.IsInvalid ? "no type" : type is GenericSig or VarZapSig ? type.FullName : WithoutAssemblyNames(type.ReflectionFullName);
				var parameters = sig.Params.Select(Name);
				if (sig.ParamsAfterSentinel is not null)
					parameters = parameters.Concat(new[] { "..." }).Concat(sig.ParamsAfterSentinel.Select(Name));
				return $"{Name(sig.RetType)}({string.Join(",", parameters)})";
			}
		}

		static string ReadMethodWithTheRuntime(byte[] image) {
			try {
				using (var loaded = new LoadedAssembly(image)) {
					var method = (System.Reflection.MethodInfo)loaded.Assembly.ManifestModule.ResolveMethod(new MDToken(Table.Method, methodRid).ToInt32())!;
					string Name(Type type) => WithoutAssemblyNames(type.FullName ?? type.ToString());
					return $"{Name(method.ReturnType)}({string.Join(",", method.GetParameters().Select(a => Name(a.ParameterType)))})";
				}
			}
			catch (Exception ex) {
				return "throws " + ex.GetType().Name;
			}
		}

		static string CallMethodWithTheRuntime(byte[] image) {
			try {
				using (var loaded = new LoadedAssembly(image))
					loaded.Assembly.GetType("Other", throwOnError: true)!.GetMethod("Call")!.Invoke(null, null);
				return "called";
			}
			catch (System.Reflection.TargetInvocationException ex) {
				return "throws " + ex.InnerException!.GetType().Name;
			}
		}

		// The runtime checks the return type and all parameters except the last one, and the JIT doesn't know the
		// length of the signature: the last parameter can be after the end of the signature.
		[Theory]
		[InlineData("00 02 01 08 0E", 5, "System.Void(System.Int32,System.String)", "called")]
		[InlineData("00 02 01 08 0E", 4, "System.Void(System.Int32,System.String)", "called")]
		[InlineData("00 02 01 08 0E", 3, "no signature", "throws TypeLoadException")]
		[InlineData("00 02 01 08 0E", 2, "no signature", "throws TypeLoadException")]
		// The last parameter is partly in the signature
		[InlineData("00 02 01 08 12 {Object}", 5, "System.Void(System.Int32,System.Object)", "called")]
		[InlineData("00 02 01 08 1D 0E", 5, "System.Void(System.Int32,System.String[])", "called")]
		public void LastParameterAfterTheEndOfTheSignature(string signature, int blobLength, string expectedDnlib, string expectedRuntime) {
			var image = CreateImage(signature, Table.Method, blobLength);

			ClrReaderComparison.AssertReadAskOnlyDotNet(expectedDnlib, ReadMethodWithDnlib(image), expectedRuntime, () => CallMethodWithTheRuntime(image));
			using (var module = ModuleDefMD.Load(image))
				Assert.Null(module.ResolveMethod(methodRid)!.MethodSig.ExtraData);
		}

		// A method signature: the calling convention (0: a static method), the number of parameters, the
		// return type and the types of the parameters
		//
		// Byte 41 (a sentinel) has no meaning in the signature of a method definition: the runtime ignores one
		// before a type (before its modifiers, and only one), but only loads the method if that type is the
		// last one of the signature. dnlib ignores it before every type, and only the signature of a
		// reference has MethodSig.ParamsAfterSentinel.
		[Theory]
		[InlineData("00 02 01 08 0E", "System.Void(System.Int32,System.String)", "System.Void(System.Int32,System.String)")]
		// The calling convention byte: 20 = has a this parameter, 40 = the this parameter is in the
		// signature, 10 = generic (the number of generic parameters follows), 1-5 and 9 = kinds of native
		// methods and methods with a variable number of arguments
		[InlineData("20 02 01 08 0E", "System.Void(System.Int32,System.String)", "throws TypeLoadException")]
		[InlineData("60 02 01 08 0E", "System.Void(System.Int32,System.String)", "throws TypeLoadException")]
		[InlineData("40 02 01 08 0E", "System.Void(System.Int32,System.String)", "throws TypeLoadException")]
		[InlineData("01 02 01 08 0E", "System.Void(System.Int32,System.String)", "throws TypeLoadException")]
		[InlineData("02 02 01 08 0E", "System.Void(System.Int32,System.String)", "throws TypeLoadException")]
		[InlineData("05 02 01 08 0E", "System.Void(System.Int32,System.String)", "System.Void(System.Int32,System.String)")]
		[InlineData("05 02 01 08 41 0E", "System.Void(System.Int32,System.String)", "System.Void(System.Int32,System.String)")]
		[InlineData("09 02 01 08 0E", "System.Void(System.Int32,System.String)", "throws TypeLoadException")]
		[InlineData("0B 02 01 08 0E", "System.Void(System.Int32,System.String)", "throws TypeLoadException")]
		[InlineData("0F 02 01 08 0E", "no signature", "throws TypeLoadException")]
		[InlineData("80 02 01 08 0E", "System.Void(System.Int32,System.String)", "System.Void(System.Int32,System.String)")]
		[InlineData("10 00 02 01 08 0E", "System.Void(System.Int32,System.String)", "System.Void(System.Int32,System.String)")]
		[InlineData("10 01 02 01 08 0E", "System.Void(System.Int32,System.String)", "System.Void(System.Int32,System.String)")]
		[InlineData("06 08", "no signature", "throws NullReferenceException")]
		[InlineData("07 02 01 08 0E", "no signature", "throws TypeLoadException")]
		// The number of parameters
		[InlineData("00 00 01", "System.Void()", "System.Void()")]
		[InlineData("00 01 01 08 0E", "System.Void(System.Int32)", "System.Void(System.Int32)")]
		[InlineData("00 03 01 08 0E", "no signature", "throws BadImageFormatException")]
		[InlineData("00 80 02 01 08 0E", "System.Void(System.Int32,System.String)", "System.Void(System.Int32,System.String)")]
		[InlineData("00", "no signature", "throws TypeLoadException")]
		[InlineData("00 02", "no signature", "throws TypeLoadException")]
		// Return types
		[InlineData("00 00 08", "System.Int32()", "System.Int32()")]
		[InlineData("00 00 10 08", "System.Int32&()", "System.Int32&()")]
		[InlineData("00 00 16", "System.TypedReference()", "System.TypedReference()")]
		[InlineData("00 00 10 16", "System.TypedReference&()", "System.TypedReference&()")]
		[InlineData("00 00 10 01", "System.Void&()", "System.Void&()")]
		[InlineData("00 00 20 {Object} 01", "System.Void()", "System.Void()")]
		[InlineData("00 00 45 08", "System.Int32()", "System.Int32()")]
		[InlineData("00 00 41", "no signature", "throws BadImageFormatException")]
		// Parameter types
		[InlineData("00 01 01 10 08", "System.Void(System.Int32&)", "System.Void(System.Int32&)")]
		[InlineData("00 01 01 10 10 08", "System.Void(System.Int32&&)", "throws TypeLoadException")]
		[InlineData("00 01 01 01", "System.Void(System.Void)", "System.Void(System.Void)")]
		[InlineData("00 01 01 16", "System.Void(System.TypedReference)", "System.Void(System.TypedReference)")]
		[InlineData("00 01 01 10 16", "System.Void(System.TypedReference&)", "System.Void(System.TypedReference&)")]
		[InlineData("00 01 01 20 {Object} 10 08", "System.Void(System.Int32&)", "System.Void(System.Int32&)")]
		[InlineData("00 01 01 10 20 {Object} 08", "System.Void(System.Int32&)", "System.Void(System.Int32&)")]
		[InlineData("00 01 01 41 08", "System.Void(System.Int32)", "System.Void(System.Int32)")]
		[InlineData("00 02 01 41 08 0E", "System.Void(System.Int32,System.String)", "throws TypeLoadException")]
		[InlineData("00 02 01 41 08 41 0E", "System.Void(System.Int32,System.String)", "throws TypeLoadException")]
		[InlineData("00 02 01 08 41 1D 41 0E", "System.Void(System.Int32,System.String[])", "System.Void(System.Int32,System.String[])")]
		[InlineData("00 02 01 08 41 1D 0E", "System.Void(System.Int32,System.String[])", "System.Void(System.Int32,System.String[])")]
		[InlineData("00 02 01 08 1D 41 0E", "System.Void(System.Int32,System.String[])", "System.Void(System.Int32,System.String[])")]
		// A sentinel in a type of the signature (before a type argument, before the type of a pointer)
		[InlineData("00 01 01 15 12 {List} 01 41 08", "System.Void(System.Collections.Generic.List`1[[System.Int32]])", "System.Void(System.Collections.Generic.List`1[[System.Int32]])")]
		[InlineData("00 01 01 0F 41 08", "System.Void(System.Int32*)", "System.Void(System.Int32*)")]
		[InlineData("00 01 41 08 41 0E", "System.Int32(System.String)", "throws TypeLoadException")]
		[InlineData("00 01 41 08 0E", "System.Int32(System.String)", "throws TypeLoadException")]
		[InlineData("00 00 41 08", "System.Int32()", "System.Int32()")]
		[InlineData("00 01 01 41 41 08", "System.Void(no type)", "throws BadImageFormatException")]
		[InlineData("00 01 01 41 20 {Object} 08", "System.Void(System.Int32)", "System.Void(System.Int32)")]
		[InlineData("00 01 01 20 {Object} 41 08", "System.Void(System.Int32)", "throws BadImageFormatException")]
		[InlineData("00 03 01 08 0E 41 08", "System.Void(System.Int32,System.String,System.Int32)", "System.Void(System.Int32,System.String,System.Int32)")]
		[InlineData("00 03 01 08 41 0E 08", "System.Void(System.Int32,System.String,System.Int32)", "throws TypeLoadException")]
		[InlineData("00 03 01 08 41 0E 41 08", "System.Void(System.Int32,System.String,System.Int32)", "throws TypeLoadException")]
		[InlineData("00 03 01 41 08 0E 08", "System.Void(System.Int32,System.String,System.Int32)", "throws TypeLoadException")]
		[InlineData("00 01 01 45 08", "System.Void(System.Int32)", "System.Void(System.Int32)")]
		// The byte before the token of the generic type of a generic instance (15): 12 = a class, 11 = a value
		// type. The runtime only checks whether it's 12: with any other byte, the type must be a value type.
		[InlineData("00 01 01 15 11 {Nullable} 01 08", "System.Void(System.Nullable`1[[System.Int32]])", "System.Void(System.Nullable`1[[System.Int32]])")]
		[InlineData("00 01 01 15 12 {Nullable} 01 08", "System.Void(System.Nullable`1[[System.Int32]])", "throws TypeLoadException")]
		[InlineData("00 01 01 15 08 {Nullable} 01 08", "System.Void(System.Nullable`1[[System.Int32]])", "System.Void(System.Nullable`1[[System.Int32]])")]
		[InlineData("00 01 01 15 00 {Nullable} 01 08", "System.Void(System.Nullable`1[[System.Int32]])", "System.Void(System.Nullable`1[[System.Int32]])")]
		[InlineData("00 01 01 15 13 {Nullable} 01 08", "System.Void(System.Nullable`1[[System.Int32]])", "System.Void(System.Nullable`1[[System.Int32]])")]
		[InlineData("00 01 01 15 1C {Nullable} 01 08", "System.Void(System.Nullable`1[[System.Int32]])", "System.Void(System.Nullable`1[[System.Int32]])")]
		[InlineData("00 01 01 15 12 {List} 01 08", "System.Void(System.Collections.Generic.List`1[[System.Int32]])", "System.Void(System.Collections.Generic.List`1[[System.Int32]])")]
		[InlineData("00 01 01 15 11 {List} 01 08", "System.Void(System.Collections.Generic.List`1[[System.Int32]])", "throws TypeLoadException")]
		[InlineData("00 01 01 15 08 {List} 01 08", "System.Void(System.Collections.Generic.List`1[[System.Int32]])", "throws TypeLoadException")]
		[InlineData("00 01 01 15 1C {List} 01 08", "System.Void(System.Collections.Generic.List`1[[System.Int32]])", "throws TypeLoadException")]
		// Fixed in this commit: dnlib didn't read the element types 3B, 3D and 3E, which the runtime only uses in
		// its own signatures but also reads in a method signature of a file. 3D = the native view of the type that
		// follows ("VALUETYPE" in System.Reflection), 3E = System.__Canon, 3B = the generic parameter with the
		// rid that follows (the module of these tests has none; dnlib has no name for it, only the rid).
		// The runtime only loads the method if the type is the last one of the signature, dnlib reads it
		// everywhere. 3F (a type of another module, a ModuleSig in dnlib) isn't here: the runtime crashes.
		[InlineData("00 01 01 3D 05", "System.Void(VALUETYPESystem.Byte)", "System.Void(VALUETYPESystem.Byte)")]
		[InlineData("00 01 01 3D 11 {DateTime}", "System.Void(VALUETYPESystem.DateTime)", "System.Void(VALUETYPESystem.DateTime)")]
		[InlineData("00 01 01 3D 12 {Object}", "System.Void(VALUETYPESystem.Object)", "System.Void(VALUETYPESystem.Object)")]
		[InlineData("00 01 01 3D 0E", "System.Void(VALUETYPESystem.String)", "System.Void(VALUETYPESystem.String)")]
		[InlineData("00 01 01 3D 1D 05", "System.Void(VALUETYPESystem.Byte[])", "System.Void(VALUETYPESystem.Byte[])")]
		[InlineData("00 01 01 1D 3D 05", "System.Void(VALUETYPESystem.Byte[])", "System.Void(VALUETYPESystem.Byte[])")]
		[InlineData("00 01 01 10 3D 05", "System.Void(VALUETYPESystem.Byte&)", "System.Void(VALUETYPESystem.Byte&)")]
		[InlineData("00 01 01 0F 3D 05", "System.Void(VALUETYPESystem.Byte*)", "System.Void(VALUETYPESystem.Byte*)")]
		[InlineData("00 01 01 3D 3D 05", "System.Void(VALUETYPEVALUETYPESystem.Byte)", "System.Void(VALUETYPEVALUETYPESystem.Byte)")]
		[InlineData("00 01 01 20 {Object} 3D 05", "System.Void(VALUETYPESystem.Byte)", "System.Void(VALUETYPESystem.Byte)")]
		[InlineData("00 01 01 3D 20 {Object} 05", "System.Void(VALUETYPESystem.Byte)", "System.Void(VALUETYPESystem.Byte)")]
		[InlineData("00 00 3D 05", "VALUETYPESystem.Byte()", "VALUETYPESystem.Byte()")]
		[InlineData("00 02 01 08 3D 05", "System.Void(System.Int32,VALUETYPESystem.Byte)", "System.Void(System.Int32,VALUETYPESystem.Byte)")]
		[InlineData("00 02 01 3D 05 08", "System.Void(VALUETYPESystem.Byte,System.Int32)", "throws TypeLoadException")]
		[InlineData("00 01 01 3E", "System.Void(System.__Canon)", "System.Void(System.__Canon)")]
		[InlineData("00 01 01 1D 3E", "System.Void(System.__Canon[])", "System.Void(System.__Canon[])")]
		[InlineData("00 00 3E", "System.__Canon()", "System.__Canon()")]
		[InlineData("00 02 01 3E 08", "System.Void(System.__Canon,System.Int32)", "throws TypeLoadException")]
		[InlineData("00 01 01 3B 01", "System.Void(GenericParam(1))", "throws BadImageFormatException")]
		[InlineData("00 01 01 3B 00", "System.Void(GenericParam(0))", "throws BadImageFormatException")]
		[InlineData("00 02 01 3B 01 08", "System.Void(GenericParam(1),System.Int32)", "throws TypeLoadException")]
		[InlineData("00 01 01 3C 08", "System.Void(no type)", "throws BadImageFormatException")]
		[InlineData("00 01 01 3A 08", "System.Void(no type)", "throws BadImageFormatException")]
		[InlineData("00 01 01 23 08", "System.Void(no type)", "throws BadImageFormatException")]
		[InlineData("00 02 01 1B 0A 00 01 08", "System.Void((fnptr),System.Int32)", "System.Void(System.Void(),System.Int32)")]
		[InlineData("00 02 01 1B 08 00 01 08", "System.Void((fnptr),System.Int32)", "System.Void(System.Void(),System.Int32)")]
		[InlineData("00 01 01 1E 00", "System.Void(!!0)", "throws BadImageFormatException")]
		// Fixed in this commit: a function pointer with the calling convention 0x0D-0x0F (or LocalSig with HasThis,
		// 0x27) made the whole method signature invalid in dnlib. The runtime reads it and the method can be called.
		[InlineData("00 00 1B 0D 00 08", "(fnptr)()", "System.Int32()()")]
		[InlineData("00 00 1B 0E 00 08", "(fnptr)()", "System.Int32()()")]
		[InlineData("00 00 1B 0F 00 08", "(fnptr)()", "System.Int32()()")]
		[InlineData("00 00 1B 27 00 08", "(fnptr)()", "System.Int32()()")]
		// Field is only a field signature if it has no other bits. The method can be called, reflection rejects it.
		[InlineData("00 02 08 1B 26 00 08 08", "System.Int32((fnptr),System.Int32)", "throws BadImageFormatException")]
		[InlineData("00 02 08 1B 66 00 08 08", "System.Int32((fnptr),System.Int32)", "throws BadImageFormatException")]
		[InlineData("00 02 08 1B 86 00 08 08", "System.Int32((fnptr),System.Int32)", "throws BadImageFormatException")]
		[InlineData("00 00 1B 07 00 08", "(fnptr)()", "throws BadImageFormatException")]
		[InlineData("00 00 1B 06 00 08", "(fnptr)()", "throws BadImageFormatException")]
		public void MethodSignature(string signature, string expectedDnlib, string expectedRuntime) {
			var image = CreateImage(signature, Table.Method);

			ClrReaderComparison.AssertRead(expectedDnlib, ReadMethodWithDnlib(image), expectedRuntime, () => ReadMethodWithTheRuntime(image));
		}

		// The System.Type of the native view of a type ("VALUETYPE" in System.Reflection) is imported as a
		// NativeValueTypeZapSig, also when it's in another type (a pointer, a by-ref type) or in another native view.
		// The imported type is equal to the System.Type.
		[Theory]
		[InlineData("00 01 01 3D 05", "System.Void(VALUETYPESystem.Byte)")]
		[InlineData("00 01 01 3D 3D 05", "System.Void(VALUETYPEVALUETYPESystem.Byte)")]
		[InlineData("00 01 01 3D 1D 05", "System.Void(VALUETYPESystem.Byte[])")]
		[InlineData("00 01 01 10 3D 05", "System.Void(VALUETYPESystem.Byte&)")]
		[InlineData("00 01 01 0F 3D 05", "System.Void(VALUETYPESystem.Byte*)")]
		[InlineData("00 01 01 3D 11 {DateTime}", "System.Void(VALUETYPESystem.DateTime)")]
		[InlineData("00 00 3D 05", "VALUETYPESystem.Byte()")]
		public void NativeValueTypeOfARuntimeMethodIsImported(string signature, string expected) {
			Assert.SkipUnless(TestRuntime.IsCoreClr,
				"Only .NET has a usable System.Type for it (in .NET Framework, eg. GetElementType() of its by-ref type is null and its FullName throws)");
			var image = CreateImage(signature, Table.Method);
			using (var loaded = new LoadedAssembly(image)) {
				var method = (System.Reflection.MethodInfo)loaded.Assembly.ManifestModule.ResolveMethod(new MDToken(Table.Method, methodRid).ToInt32())!;
				var imported = new Importer(new ModuleDefUser("Importer.dll")).Import(method);
				var sig = imported.MethodSig!;
				string Name(TypeSig? type) => WithoutAssemblyNames(type!.ReflectionFullName);
				Assert.Equal(expected, $"{Name(sig.RetType)}({string.Join(",", sig.Params.Select(Name))})");
				var types = sig.Params.Count == 0 ? new[] { (sig.RetType, method.ReturnType) } : new[] { (sig.Params[0], method.GetParameters()[0].ParameterType) };
				var (importedType, reflectionType) = types[0];
				Assert.True(new SigComparer().Equals(importedType, reflectionType), $"{importedType} != {reflectionType}");
			}
		}

		// Fixed in this commit: the parameters after a sentinel were in MethodSig.ParamsAfterSentinel, so the
		// method had fewer parameters than the method the runtime loads
		[Fact]
		public void SentinelInTheSignatureOfAMethodDefinitionIsIgnored() {
			var image = CreateImage("00 02 01 08 41 0E", Table.Method);

			using (var module = ModuleDefMD.Load(image)) {
				var method = module.ResolveMethod(methodRid)!;
				Assert.Null(method.MethodSig.ParamsAfterSentinel);
				Assert.Equal(new[] { "System.Int32", "System.String" }, method.MethodSig.Params.Select(a => a.FullName));
				Assert.Equal(new[] { "System.Int32", "System.String" }, method.Parameters.Select(a => a.Type.FullName));
			}
		}

		// Fixed in this commit: the runtime ignores a sentinel when it creates the type of a function pointer, so
		// the type has all the parameters. SigComparer said that a signature with parameters after a sentinel is
		// never equal to a System.Type. dnlib still reads and writes the sentinel: the runtime compares it when
		// it compares two signatures (MetaSig::CompareElementType()).
		[Theory]
		[InlineData("00 01 01 1B 00 02 01 08 41 0E", "System.Void (System.Int32,...,System.String)", "System.Void(System.Void(System.Int32, System.String))")]
		[InlineData("00 01 01 1B 00 02 01 41 08 0E", "System.Void (...,System.Int32,System.String)", "System.Void(System.Void(System.Int32, System.String))")]
		[InlineData("00 01 01 1B 00 02 01 41 08 41 0E", "System.Void (...,System.Int32,System.String)", "System.Void(System.Void(System.Int32, System.String))")]
		[InlineData("00 01 01 1B 05 02 01 08 41 0E", "System.Void (System.Int32,...,System.String)", "System.Void(System.Void(System.Int32, System.String, ...))")]
		public void FunctionPointerWithASentinelIsEqualToTheTypeOfTheRuntime(string signature, string expectedDnlib, string expectedRuntime) {
			var image = CreateImage(signature, Table.Method);

			using (var module = ModuleDefMD.Load(image)) {
				var fnPtr = module.ResolveMethod(methodRid)!.MethodSig.Params[0];
				Assert.Equal(expectedDnlib, fnPtr.FullName);
				Assert.Equal(new[] { "System.Int32", "System.String" }, ((FnPtrSig)fnPtr).MethodSig.Params.Concat(((FnPtrSig)fnPtr).MethodSig.ParamsAfterSentinel!).Select(a => a.FullName));

				ClrReaderComparison.AssertRead("System.Void((fnptr))", ReadMethodWithDnlib(image), expectedRuntime, () => ReadMethodWithTheRuntime(image));
				// Only .NET 8+ has function pointer types (it's an IntPtr in .NET Framework)
				if (!TestRuntime.IsCoreClr || ClrReaderComparison.IsRuntimeNotAsked)
					return;
				using (var loaded = new LoadedAssembly(image)) {
					var method = loaded.Assembly.ManifestModule.ResolveMethod(new MDToken(Table.Method, methodRid).ToInt32())!;
					var type = method.GetParameters()[0].ParameterType;
					Assert.True(new SigComparer().Equals(fnPtr, type));
					Assert.True(new SigComparer().Equals(type, fnPtr));
				}
			}
		}

		// The signature of the property (the indexer of Indexed) is then the bytes
		static byte[] CreateImageWithProperty(string signature) {
			var bytes = ParseSignature(signature);
			Assert.True(bytes.Length < 0x80);
			int heapLength = new MetadataBlock(baseImage).GetStream("#Blob").Data.Length;
			var patcher = new MetadataPatcher(baseImage);
			Assert.Equal(1U, patcher.GetRowCount(Table.Property));
			patcher.SetCell(Table.Property, 1, "Type", (uint)heapLength);
			var block = new MetadataBlock(patcher.ToArray());
			block.RemoveStream(ClrReaderComparison.PaddingStreamName);
			var heap = block.GetStream("#Blob");
			heap.Data = heap.Data.Concat(new[] { (byte)bytes.Length }).Concat(bytes).ToArray();
			return block.Write();
		}

		// "type [parameter type,parameter type]"
		static string ReadPropertyWithDnlib(byte[] image) {
			using (var module = ModuleDefMD.Load(image)) {
				var sig = module.ResolveProperty(1)!.PropertySig;
				if (sig.IsInvalid)
					return "no signature";
				string Name(TypeSig? type) => type is null || type.IsInvalid ? "no type" : WithoutAssemblyNames(type.ReflectionFullName);
				return $"{Name(sig.RetType)} [{string.Join(",", sig.Params.Select(Name))}]";
			}
		}

		// System.Reflection reads the types of the parameters of the signature for PropertyInfo.ToString()
		static string ReadPropertyWithTheRuntime(byte[] image) {
			try {
				using (var loaded = new LoadedAssembly(image)) {
					var property = loaded.Assembly.GetType("Indexed")!.GetProperties().Single();
					return property.ToString()!;
				}
			}
			catch (Exception ex) {
				return "throws " + ex.GetType().Name;
			}
		}

		// A property signature: the calling convention (08: a property, 20: has a this parameter), the number of
		// parameters, the type of the property and the types of the parameters.
		//
		// Fixed in this commit: byte 41 (a sentinel) has no meaning in the signature of a property, the runtime
		// ignores one before every type. The parameters after it were in PropertySig.ParamsAfterSentinel, so the
		// property had fewer parameters than the property the runtime loads.
		[Theory]
		[InlineData("28 02 08 08 0E", "System.Int32 [System.Int32,System.String]", "Int32 Item [Int32, System.String]")]
		[InlineData("28 02 08 08 41 0E", "System.Int32 [System.Int32,System.String]", "Int32 Item [Int32, System.String]")]
		[InlineData("28 02 08 41 08 0E", "System.Int32 [System.Int32,System.String]", "Int32 Item [Int32, System.String]")]
		[InlineData("28 02 08 41 08 41 0E", "System.Int32 [System.Int32,System.String]", "Int32 Item [Int32, System.String]")]
		[InlineData("28 02 41 08 08 0E", "System.Int32 [System.Int32,System.String]", "Int32 Item [Int32, System.String]")]
		[InlineData("28 02 08 08 0E 41", "System.Int32 [System.Int32,System.String]", "Int32 Item [Int32, System.String]")]
		[InlineData("28 00 41 08", "System.Int32 []", "Int32 Item")]
		[InlineData("08 02 08 08 41 0E", "System.Int32 [System.Int32,System.String]", "Int32 Item [Int32, System.String]")]
		// The vararg calling convention: dnlib reads it as a property signature too
		[InlineData("25 02 08 08 41 0E", "System.Int32 [System.Int32,System.String]", "Int32 Item [Int32, System.String, ...]")]
		public void PropertySignature(string signature, string expectedDnlib, string expectedRuntime) {
			var image = CreateImageWithProperty(signature);

			using (var module = ModuleDefMD.Load(image))
				Assert.Null(module.ResolveProperty(1)!.PropertySig.ParamsAfterSentinel);
			ClrReaderComparison.AssertRead(expectedDnlib, ReadPropertyWithDnlib(image), expectedRuntime, () => ReadPropertyWithTheRuntime(image));
		}

		// The signature is then the one of the first row of the TypeSpec table
		static byte[] CreateImageWithTypeSpec(string signature) {
			var bytes = ParseSignature(signature);
			Assert.True(bytes.Length < 0x80);
			int heapLength = new MetadataBlock(baseImage).GetStream("#Blob").Data.Length;
			var patcher = new MetadataPatcher(baseImage);
			Assert.Equal(1U, patcher.GetRowCount(Table.TypeSpec));
			patcher.SetCell(Table.TypeSpec, 1, "Signature", (uint)heapLength);
			var block = new MetadataBlock(patcher.ToArray());
			block.RemoveStream(ClrReaderComparison.PaddingStreamName);
			var heap = block.GetStream("#Blob");
			heap.Data = heap.Data.Concat(new[] { (byte)bytes.Length }).Concat(bytes).ToArray();
			return block.Write();
		}

		static string ReadTypeSpecWithDnlib(byte[] image) {
			using (var module = ModuleDefMD.Load(image)) {
				var type = module.ResolveTypeSpec(1)!.TypeSig;
				if (type.IsInvalid)
					return "no type";
				// The reflection name of a function pointer doesn't show its signature, and the reflection full
				// name of a generic parameter with a rid is an empty string
				if (type is FnPtrSig or VarZapSig)
					return type.FullName;
				return WithoutAssemblyNames(type.ReflectionFullName);
			}
		}

		static string ReadTypeSpecWithTheRuntime(byte[] image) {
			try {
				using (var loaded = new LoadedAssembly(image)) {
					var type = loaded.Assembly.ManifestModule.ResolveType(new MDToken(Table.TypeSpec, 1).ToInt32());
					return WithoutAssemblyNames(type.FullName ?? type.ToString());
				}
			}
			catch (Exception ex) {
				return "throws " + ex.GetType().Name;
			}
		}

		// A row of the TypeSpec table is a type that isn't a class of the TypeDef or the TypeRef table: a generic
		// instance, an array, a pointer. Its signature is only the type (no first byte like a field signature).
		// {TypeSpec} is the token of the row itself.
		[Theory]
		[InlineData("15 12 {List} 01 0A", "System.Collections.Generic.List`1[[System.Int64]]", "System.Collections.Generic.List`1[[System.Int64]]")]
		[InlineData("15 12 {List} 01 08", "System.Collections.Generic.List`1[[System.Int32]]", "System.Collections.Generic.List`1[[System.Int32]]")]
		[InlineData("15 12 {List} 01 15 12 {List} 01 08", "System.Collections.Generic.List`1[[System.Collections.Generic.List`1[[System.Int32]]]]", "System.Collections.Generic.List`1[[System.Collections.Generic.List`1[[System.Int32]]]]")]
		// Types that need no TypeSpec row
		[InlineData("08", "System.Int32", "System.Int32")]
		[InlineData("0E", "System.String", "System.String")]
		[InlineData("1C", "System.Object", "System.Object")]
		[InlineData("01", "System.Void", "System.Void")]
		[InlineData("16", "System.TypedReference", "System.TypedReference")]
		[InlineData("12 {Object}", "System.Object", "System.Object")]
		[InlineData("11 {DateTime}", "System.DateTime", "System.DateTime")]
		[InlineData("12 {DateTime}", "System.DateTime", "throws TypeLoadException")]
		[InlineData("11 {Object}", "System.Object", "throws TypeLoadException")]
		[InlineData("12 {Marker}", "Marker", "Marker")]
		// Arrays, pointers, references, function pointers
		[InlineData("1D 08", "System.Int32[]", "System.Int32[]")]
		[InlineData("14 08 02 00 00", "System.Int32[,]", "System.Int32[,]")]
		[InlineData("0F 08", "System.Int32*", "System.Int32*")]
		[InlineData("0F 01", "System.Void*", "System.Void*")]
		[InlineData("10 08", "System.Int32&", "System.Int32&")]
		[InlineData("1B 00 00 01", "System.Void ()", "System.Void()")]
		[InlineData("1B 00 01 08 0E", "System.Int32 (System.String)", "System.Int32(System.String)")]
		// Generic parameters: the row has no type or method that they belong to (the reflection full name of a type with
		// a generic parameter is an empty string, also in a generic argument)
		[InlineData("13 00", "", "throws ArgumentException")]
		[InlineData("1E 00", "", "throws ArgumentException")]
		[InlineData("15 12 {List} 01 13 00", "", "throws ArgumentException")]
		// Generic instances that aren't valid
		[InlineData("15 12 {List} 00", "System.Collections.Generic.List`1[]", "throws TypeLoadException")]
		[InlineData("15 12 {List} 02 08 08", "System.Collections.Generic.List`1[[System.Int32],[System.Int32]]", "throws TypeLoadException")]
		[InlineData("15 12 {List} 01", "no type", "throws ArgumentException")]
		[InlineData("15 12 {List}", "no type", "throws ArgumentException")]
		[InlineData("15 11 {List} 01 08", "System.Collections.Generic.List`1[[System.Int32]]", "throws TypeLoadException")]
		[InlineData("15 12 {DateTime} 01 08", "System.DateTime[[System.Int32]]", "throws TypeLoadException")]
		[InlineData("15 12 {Object} 01 08", "System.Object[[System.Int32]]", "throws TypeLoadException")]
		[InlineData("15 08 01 08", "no type", "throws ArgumentException")]
		[InlineData("15 15 12 {List} 01 08 01 08", "no type", "throws ArgumentException")]
		[InlineData("15 12 {List} 01 01", "System.Collections.Generic.List`1[[System.Void]]", "throws TypeLoadException")]
		[InlineData("15 12 {List} 01 10 08", "System.Collections.Generic.List`1[[System.Int32&]]", "throws TypeLoadException")]
		[InlineData("15 12 {List} 01 0F 08", "System.Collections.Generic.List`1[[System.Int32*]]", "throws TypeLoadException")]
		// Things before the type, and bytes that aren't a type
		[InlineData("1F {Object} 08", "System.Int32", "System.Int32")]
		[InlineData("20 {Object} 08", "System.Int32", "System.Int32")]
		[InlineData("45 08", "System.Int32", "System.Int32")]
		[InlineData("41 08", "System.Int32", "System.Int32")]
		// A sentinel in the type or before it
		[InlineData("15 12 {List} 01 41 08", "System.Collections.Generic.List`1[[System.Int32]]", "System.Collections.Generic.List`1[[System.Int32]]")]
		[InlineData("1D 41 08", "System.Int32[]", "System.Int32[]")]
		[InlineData("41 1D 08", "System.Int32[]", "System.Int32[]")]
		[InlineData("41 15 12 {List} 01 08", "System.Collections.Generic.List`1[[System.Int32]]", "System.Collections.Generic.List`1[[System.Int32]]")]
		[InlineData("06 08", "System.Int16", "System.Int16")]
		[InlineData("00", "no type", "throws ArgumentException")]
		[InlineData("FF", "no type", "throws ArgumentException")]
		[InlineData("", "no type", "throws ArgumentException")]
		[InlineData("08 FF", "System.Int32", "System.Int32")]
		[InlineData("15 12 {List} 01 08 FF FF", "System.Collections.Generic.List`1[[System.Int32]]", "System.Collections.Generic.List`1[[System.Int32]]")]
		// A type that is made of itself
		[InlineData("12 {TypeSpec}", "<<<NULL>>>", "throws ArgumentException")]
		[InlineData("11 {TypeSpec}", "<<<NULL>>>", "throws ArgumentException")]
		[InlineData("1D 12 {TypeSpec}", "<<<NULL>>>[]", "throws ArgumentException")]
		[InlineData("0F 12 {TypeSpec}", "<<<NULL>>>*", "throws ArgumentException")]
		[InlineData("15 12 {TypeSpec} 01 08", "<<<NULL>>>[[System.Int32]]", "throws ArgumentException")]
		[InlineData("15 12 {List} 01 12 {TypeSpec}", "System.Collections.Generic.List`1[[<<<NULL>>>, <<<NULL>>>]]", "throws ArgumentException")]
		public void TypeOfATypeSpecRow(string signature, string expectedDnlib, string expectedRuntime) {
			var image = CreateImageWithTypeSpec(signature);

			ClrReaderComparison.AssertRead(expectedDnlib, ReadTypeSpecWithDnlib(image), expectedRuntime, () => ReadTypeSpecWithTheRuntime(image));
		}
	}
}
