// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using dnlib.DotNet;
using dnlib.Tests.Writer;
using Xunit;

namespace dnlib.Tests.Importing {
	/// <summary>
	/// A <see cref="MetadataLoadContext"/> has its own core library (its <c>System.Int32</c> isn't <c>typeof(int)</c>) and its
	/// modules can't resolve metadata tokens. Its types and members are imported and compared like the runtime's.
	/// </summary>
	public sealed class MetadataLoadContextImportTests : IDisposable {
		public class Generic<T> {
			public T Field = default!;
			public List<T>? OtherField;
			public T Method<U>(U value, int[] array, ref string text) => Field;
			public Generic(T value) { }
			public static void Same(T value) { }
			public static void Same(int value) { }
		}

		readonly MetadataLoadContext context;
		readonly Type generic;
		readonly Importer importer;

		public MetadataLoadContextImportTests() {
			var files = Directory.GetFiles(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "*.dll")
				.Concat(Directory.GetFiles(Path.GetDirectoryName(typeof(MetadataLoadContextImportTests).Assembly.Location)!, "*.dll"))
				.Concat([typeof(MetadataLoadContextImportTests).Assembly.Location])
				.GroupBy(a => Path.GetFileName(a), StringComparer.OrdinalIgnoreCase).Select(a => a.First());
			context = new MetadataLoadContext(new PathAssemblyResolver(files), typeof(object).Assembly.GetName().Name);
			generic = context.LoadFromAssemblyPath(typeof(MetadataLoadContextImportTests).Assembly.Location).GetType(typeof(Generic<>).FullName!, throwOnError: true)!;
			var module = new ModuleDefUser("Test.dll", null, new AssemblyRefUser(typeof(object).Assembly.GetName()));
			new AssemblyDefUser("Test").Modules.Add(module);
			importer = new Importer(module);
		}

		public void Dispose() => context.Dispose();

		Type CoreType(Type type) => context.CoreAssembly!.GetType(type.FullName!, throwOnError: true)!;

		[Fact]
		public void CoreLibraryTypes() {
			foreach (var type in new[] {
				typeof(void), typeof(bool), typeof(char), typeof(sbyte), typeof(byte), typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong),
				typeof(float), typeof(double), typeof(string), typeof(TypedReference), typeof(IntPtr), typeof(UIntPtr), typeof(object), typeof(Version), typeof(Guid),
			}) {
				var contextType = CoreType(type);
				Assert.NotSame(type, contextType);
				var imported = importer.ImportAsTypeSig(contextType);
				Assert.Equal(importer.ImportAsTypeSig(type).ElementType, imported.ElementType);
				Assert.Equal(type.FullName, imported.FullName);
				Assert.True(new SigComparer().Equals(imported, contextType));
				Assert.Equal(new SigComparer().GetHashCode(imported), new SigComparer().GetHashCode(contextType));
			}
		}

#if NET
		// The core library of most modules is a reference assembly, not the implementation
		[Fact]
		public void TypesAreEqualToTheTypesOfAReferenceAssembly() {
			var module = new ModuleDefUser("Test2.dll", null, new AssemblyRefUser("System.Runtime", new Version(10, 0, 0, 0), new PublicKeyToken("b03f5f7f11d50a3a")));
			new AssemblyDefUser("Test2").Modules.Add(module);
			var comparer = new SigComparer(SigComparerOptions.CompareMethodFieldDeclaringType);

			Assert.True(comparer.Equals(module.CorLibTypes.Int32, CoreType(typeof(int))));
			Assert.False(comparer.Equals(module.CorLibTypes.Int32, CoreType(typeof(long))));
			var method = generic.MakeGenericType(CoreType(typeof(int))).GetMethod(nameof(Generic<>.Method));
			Assert.True(comparer.Equals(new Importer(module).Import(method), method));
		}
#endif

		static string WithoutModifiers(TypeSig type) => type.FullName.Replace(" modopt(System.Runtime.CompilerServices.IsConst)", "");

		// The context's own modified types, eg. the parameter type of a C++/CLI method with a 'const int&' parameter
		[Fact]
		public void ModifiersInsideOtherTypes() {
			var created = new CreatedModule();
			var types = created.Module.CorLibTypes;
			var constInt = new CModOptSig(types.GetTypeRef("System.Runtime.CompilerServices", "IsConst"), types.Int32);
			var signatures = new TypeSig[] {
				new ByRefSig(constInt),
				new SZArraySig(constInt),
				new SZArraySig(new SZArraySig(constInt)),
				new PtrSig(constInt),
				new GenericInstSig(new ClassSig(types.GetTypeRef("System.Collections.Generic", "List`1")), constInt),
			};
			for (int i = 0; i < signatures.Length; i++)
				created.AddMethod("Method" + i).MethodSig!.Params.Add(signatures[i]);
			var type = context.LoadFromByteArray(created.Write()).GetType("Ns.Type")!;
			var comparer = new SigComparer(SigComparerOptions.CompareMethodFieldDeclaringType);

			for (int i = 0; i < signatures.Length; i++) {
				var method = type.GetMethod("Method" + i)!;
				var imported = importer.Import(method);
				// The context loses some of the modifiers
				Assert.Equal(WithoutModifiers(signatures[i]), WithoutModifiers(imported.MethodSig!.Params[0]));
				Assert.True(comparer.Equals(imported, method));
				Assert.True(comparer.Equals(created.Type.FindMethod("Method" + i), method));
				Assert.Equal(comparer.GetHashCode(imported), comparer.GetHashCode(method));
			}
		}

		[Fact]
		public void MembersAreImportedLikeTheRuntimesMembers() {
			const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
			int count = 0;
			foreach (var (type, contextType) in new[] {
				(typeof(Generic<>), generic),
				(typeof(Generic<int>), generic.MakeGenericType(CoreType(typeof(int)))),
			}) {
				foreach (var member in type.GetMembers(flags)) {
					var contextMember = contextType.GetMembers(flags).Single(a => a.MetadataToken == member.MetadataToken);
					var comparer = new SigComparer(SigComparerOptions.CompareMethodFieldDeclaringType);
					if (member is FieldInfo field) {
						var imported = importer.Import((FieldInfo)contextMember);
						Assert.Equal(importer.Import(field).FullName, imported.FullName);
						Assert.True(comparer.Equals(imported, (FieldInfo)contextMember));
						Assert.Equal(comparer.GetHashCode(imported), comparer.GetHashCode((FieldInfo)contextMember));
					}
					else {
						var method = (MethodBase)member;
						var contextMethod = (MethodBase)contextMember;
						if (method is MethodInfo { IsGenericMethodDefinition: true } genericMethod) {
							method = genericMethod.MakeGenericMethod(typeof(string));
							contextMethod = ((MethodInfo)contextMethod).MakeGenericMethod(CoreType(typeof(string)));
						}
						var imported = importer.Import(contextMethod);
						Assert.Equal(importer.Import(method).FullName, imported.FullName);
						Assert.True(comparer.Equals(imported, contextMethod));
						Assert.Equal(comparer.GetHashCode(imported), comparer.GetHashCode(contextMethod));
					}
					count++;
				}
			}
			Assert.Equal(12, count);
		}
	}
}
