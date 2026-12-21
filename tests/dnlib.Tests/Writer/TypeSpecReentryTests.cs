// dnlib: See LICENSE.txt for more info

using System.Globalization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// The writer adds a TypeSpec row by writing its signature, which adds the types in the signature, which adds
	/// their custom attributes. If such an attribute uses the TypeSpec itself, the writer is asked for the
	/// TypeSpec again before it has finished the first time. The test input:
	/// <code>
	/// class Derived : Base&lt;int&gt;          // the base type is the TypeSpec
	/// // The reference to Base`1 has an attribute whose constructor is a method of Base&lt;int&gt;
	/// </code>
	/// </summary>
	public class TypeSpecReentryTests {
		static ModuleDefUser CreateModule(out TypeSpecUser typeSpec) {
			var module = new ModuleDefUser("Test.dll");
			new AssemblyDefUser("Test", new Version(1, 0, 0, 0)).Modules.Add(module);
			var baseRef = new TypeRefUser(module, "Ns", "Base`1", new AssemblyRefUser("Library", new Version(1, 0, 0, 0)));
			typeSpec = new TypeSpecUser(new GenericInstSig(new ClassSig(baseRef), module.CorLibTypes.Int32));
			var constructorOfTheTypeSpec = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void), typeSpec);
			baseRef.CustomAttributes.Add(new CustomAttribute(constructorOfTheTypeSpec));
			module.Types.Add(new TypeDefUser("Ns", "Derived", typeSpec));
			return module;
		}

		static void AssertIsWrittenCorrectly(byte[] image) {
			using (var module = ModuleDefMD.Load(image)) {
				// One TypeSpec row: the base type and the declaring type of the attribute's constructor
				Assert.Equal(1U, module.TablesStream.TypeSpecTable.Rows);
				var baseType = Assert.IsType<TypeSpec>(module.Find("Ns.Derived", isReflectionName: true)!.BaseType, exactMatch: false);
				Assert.Equal("Ns.Base`1<System.Int32>", baseType.FullName);
				var baseRef = module.GetTypeRefs().Single(a => a.Name == "Base`1");
				var attribute = Assert.Single(baseRef.CustomAttributes);
				Assert.Same(baseType, attribute.Constructor.DeclaringType);
			}
		}

		// Fixed in 8b44feab: it was the error "TypeSpec has an infinite TypeSig loop"
		[Fact]
		public void TypeSpecThatACustomAttributeOfATypeInItsSignatureUsesIsWritten() {
			var module = CreateModule(out _);
			var stream = new MemoryStream();

			module.Write(stream);

			AssertIsWrittenCorrectly(stream.ToArray());
		}

		// The same with the writer that keeps the tokens of a module that was read from a file
		[Fact]
		public void TheSameWhenTheTokensArePreserved() {
			var stream = new MemoryStream();
			CreateModule(out _).Write(stream);

			using (var module = ModuleDefMD.Load(stream.ToArray())) {
				var options = new ModuleWriterOptions(module);
				options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
				var writtenAgain = new MemoryStream();
				module.Write(writtenAgain, options);

				AssertIsWrittenCorrectly(writtenAgain.ToArray());
			}
		}

		// The TypeSpec is Base<X, Y>, and the references to X and to Y each have an attribute whose constructor is a
		// method of Base<X, Y>. Writing the signature adds X, whose attribute adds the TypeSpec again, which writes
		// the signature again and adds Y, whose attribute added the TypeSpec a third time. The old code reported a
		// false "infinite TypeSig loop" error. Now Y's attribute is added after X's, when the TypeSpec has a rid.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void TypeSpecThatAttributesOfTwoTypesInItsSignatureUseIsWritten(bool preserveTokens) {
			var module = new ModuleDefUser("Test.dll");
			new AssemblyDefUser("Test", new Version(1, 0, 0, 0)).Modules.Add(module);
			var library = new AssemblyRefUser("Library", new Version(1, 0, 0, 0));
			var baseRef = new TypeRefUser(module, "Ns", "Base`2", library);
			var x = new TypeRefUser(module, "Ns", "X", library);
			var y = new TypeRefUser(module, "Ns", "Y", library);
			var typeSpec = new TypeSpecUser(new GenericInstSig(new ClassSig(baseRef), new ClassSig(x), new ClassSig(y)));
			var constructor1 = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void), typeSpec);
			var constructor2 = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.Int32), typeSpec);
			x.CustomAttributes.Add(new CustomAttribute(constructor1));
			y.CustomAttributes.Add(new CustomAttribute(constructor2, [new CAArgument(module.CorLibTypes.Int32, 1)]));
			module.Types.Add(new TypeDefUser("Ns", "Derived", typeSpec));

			byte[] Write(ModuleDef moduleToWrite, bool preserve) {
				var logger = new ErrorCollector();
				var options = new ModuleWriterOptions(moduleToWrite) { Logger = logger };
				if (preserve)
					options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
				var stream = new MemoryStream();
				moduleToWrite.Write(stream, options);
				Assert.Empty(logger.Errors);
				return stream.ToArray();
			}

			var image = Write(module, false);
			if (preserveTokens) {
				using (var read = ModuleDefMD.Load(image))
					image = Write(read, true);
			}

			using (var read = ModuleDefMD.Load(image)) {
				Assert.Equal(1U, read.TablesStream.TypeSpecTable.Rows);
				var baseType = Assert.IsType<TypeSpec>(read.Find("Ns.Derived", isReflectionName: true)!.BaseType, exactMatch: false);
				Assert.Equal("Ns.Base`2<Ns.X,Ns.Y>", baseType.FullName);
				foreach (var name in new[] { "X", "Y" }) {
					var attribute = Assert.Single(read.GetTypeRefs().Single(a => a.Name == name).CustomAttributes);
					Assert.Same(baseType, attribute.Constructor.DeclaringType);
				}
			}
		}

		// A TypeSpec whose signature has the TypeSpec itself is still an error: such a signature has no end
		[Fact]
		public void TypeSpecThatIsInItsOwnSignatureIsAnError() {
			var module = CreateModule(out _);
			var typeSpec = new TypeSpecUser();
			typeSpec.TypeSig = new SZArraySig(new ClassSig(typeSpec));
			module.Types.Add(new TypeDefUser("Ns", "Looping", typeSpec));

			var exception = Assert.Throws<ModuleWriterException>(() => module.Write(new MemoryStream()));

			Assert.Contains("can't have a TypeSpec", exception.Message, StringComparison.Ordinal);
		}

		sealed class ErrorCollector : ILogger {
			public readonly List<string> Errors = new List<string>();
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				if (loggerEvent == LoggerEvent.Error)
					Errors.Add(string.Format(CultureInfo.InvariantCulture, format, args));
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent != LoggerEvent.Error;
		}

		// If the errors are ignored, the loop is found when the TypeSpec is added again while its signature is
		// written, with the normal writer and with the one that keeps the tokens. The file is still written.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void TypeSpecThatIsInItsOwnSignatureIsAnInfiniteLoop(bool preserveTokens) {
			var stream = new MemoryStream();
			CreateModule(out _).Write(stream);
			using (var module = ModuleDefMD.Load(stream.ToArray())) {
				var typeSpec = new TypeSpecUser();
				typeSpec.TypeSig = new SZArraySig(new ClassSig(typeSpec));
				module.Types.Add(new TypeDefUser("Ns", "Looping", typeSpec));
				var logger = new ErrorCollector();
				var options = new ModuleWriterOptions(module) { Logger = logger };
				if (preserveTokens)
					options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
				var written = new MemoryStream();

				module.Write(written, options);

				Assert.Contains(logger.Errors, a => a.Contains("has an infinite TypeSig loop"));
				using (var read = ModuleDefMD.Load(written.ToArray()))
					Assert.NotNull(read.Find("Ns.Looping", isReflectionName: true));
			}
		}
	}
}
