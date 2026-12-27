// dnlib: See LICENSE.txt for more info

using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.Tests.Writer;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// The type of an enum's instance field can be <c>valuetype System.Byte</c> instead of <c>uint8</c>. Mono loads such an
	/// enum, the CLR doesn't.
	/// </summary>
	public class EnumWithAValueTypeFieldTests {
		[Fact]
		public void UnderlyingTypeIsThePrimitiveType() {
			var created = new CreatedModule();
			var module = created.Module;
			var corLib = module.CorLibTypes;
			var enumType = new TypeDefUser("Ns", "Enum", corLib.GetTypeRef("System", "Enum")) { Attributes = TypeAttributes.Public | TypeAttributes.Sealed };
			enumType.Fields.Add(new FieldDefUser("value__", new FieldSig(new ValueTypeSig(corLib.Byte.TypeDefOrRef)), FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName));
			module.Types.Add(enumType);
			var enumSig = new ValueTypeSig(enumType);
			var attribute = new TypeDefUser("Ns", "TestAttribute", corLib.GetTypeRef("System", "Attribute")) { Attributes = TypeAttributes.Public };
			module.Types.Add(attribute);
			var constructor = new MethodDefUser(".ctor", MethodSig.CreateInstance(corLib.Void, enumSig), MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName) { Body = new dnlib.DotNet.Emit.CilBody() };
			constructor.Body.Instructions.Add(dnlib.DotNet.Emit.OpCodes.Ret.ToInstruction());
			attribute.Methods.Add(constructor);
			enumType.CustomAttributes.Add(new CustomAttribute(constructor, new[] { new CAArgument(enumSig, (byte)5) }));
			Assert.Same(corLib.Byte, enumType.GetEnumUnderlyingType());
			var stream = new MemoryStream();
			module.Write(stream);

			using var read = ModuleDefMD.Load(stream.ToArray());
			var readEnum = read.Find("Ns.Enum", isReflectionName: true)!;
			Assert.Equal(ElementType.U1, readEnum.GetEnumUnderlyingType()!.ElementType);
			// The value couldn't be read
			var customAttribute = Assert.Single(readEnum.CustomAttributes);
			Assert.False(customAttribute.IsRawBlob);
			Assert.Equal((byte)5, customAttribute.ConstructorArguments.Single().Value);
		}
	}
}
