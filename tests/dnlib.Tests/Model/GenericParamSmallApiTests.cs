// dnlib: See LICENSE.txt for more info

using System;
using System.Linq;
using System.Threading;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Pdb;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// Small members of <see cref="GenericParam"/> and <see cref="GenericParamConstraint"/> that no other test
	/// checked: the <c>Has*</c> properties, variance and special constraints, <c>ToString()</c>, their custom
	/// debug infos in a portable PDB, and the constraints of a generic parameter whose method is in the method
	/// list of two types.
	/// </summary>
	public class GenericParamSmallApiTests {
		// A subclass can create the custom attributes when they're needed, like dnlib's own class for a row of a file
		sealed class GenericParamWithLazyAttribute : GenericParam {
			protected override void InitializeCustomAttributes() {
				var attributes = new CustomAttributeCollection();
				attributes.Add(new CustomAttribute(null));
				Interlocked.CompareExchange(ref customAttributes, attributes, null);
			}
		}

		static PdbCustomDebugInfo CreateInfo() => new PdbUnknownCustomDebugInfo(Guid.NewGuid(), new byte[] { 1 });

		// Found by mutation testing: a new generic parameter has no custom debug infos and no constraints, it has
		// them when one was added
		[Fact]
		public void GenericParamHasPropertiesFollowTheLists() {
			var genericParam = new GenericParamUser(0, GenericParamAttributes.NonVariant, "T");
			Assert.False(genericParam.HasCustomAttributes);
			Assert.False(genericParam.HasCustomDebugInfos);
			Assert.False(genericParam.HasGenericParamConstraints);

			genericParam.CustomAttributes.Add(new CustomAttribute(null));
			genericParam.CustomDebugInfos.Add(CreateInfo());
			genericParam.GenericParamConstraints.Add(new GenericParamConstraintUser(new TypeRefUser(null, "Ns", "Constraint")));

			Assert.True(genericParam.HasCustomAttributes);
			Assert.True(genericParam.HasCustomDebugInfos);
			Assert.True(genericParam.HasGenericParamConstraints);
		}

		// Found by mutation testing: HasCustomAttributes of a subclass that creates its custom attributes when they're
		// needed is true if it creates one, also when it's the first thing that is asked
		[Fact]
		public void HasCustomAttributesCreatesTheCollectionOfASubclass() =>
			Assert.True(new GenericParamWithLazyAttribute().HasCustomAttributes);

		// Found by mutation testing: a new constraint has no custom attributes and no custom debug infos, it has
		// them when one was added
		[Fact]
		public void ConstraintHasPropertiesFollowTheLists() {
			var constraint = new GenericParamConstraintUser(new TypeRefUser(null, "Ns", "Constraint"));
			Assert.False(constraint.HasCustomAttributes);
			Assert.False(constraint.HasCustomDebugInfos);

			constraint.CustomAttributes.Add(new CustomAttribute(null));
			constraint.CustomDebugInfos.Add(CreateInfo());

			Assert.True(constraint.HasCustomAttributes);
			Assert.True(constraint.HasCustomDebugInfos);
		}

		// Found by mutation testing: IsCovariant and IsContravariant are the variance
		[Theory]
		[InlineData(GenericParamAttributes.NonVariant, true, false, false)]
		[InlineData(GenericParamAttributes.Covariant, false, true, false)]
		[InlineData(GenericParamAttributes.Contravariant, false, false, true)]
		[InlineData(GenericParamAttributes.Covariant | GenericParamAttributes.ReferenceTypeConstraint, false, true, false)]
		public void VariancePropertiesAreTheVariance(GenericParamAttributes flags, bool isNonVariant, bool isCovariant, bool isContravariant) {
			var genericParam = new GenericParamUser(0, flags, "T");

			Assert.Equal(isNonVariant, genericParam.IsNonVariant);
			Assert.Equal(isCovariant, genericParam.IsCovariant);
			Assert.Equal(isContravariant, genericParam.IsContravariant);
		}

		// Found by mutation testing: SpecialConstraint replaces the special constraints only, and
		// HasNoSpecialConstraint is true if there's none
		[Fact]
		public void SpecialConstraintReplacesOnlyTheSpecialConstraints() {
			var genericParam = new GenericParamUser(0, GenericParamAttributes.Covariant | GenericParamAttributes.ReferenceTypeConstraint, "T");
			Assert.False(genericParam.HasNoSpecialConstraint);

			genericParam.SpecialConstraint = GenericParamAttributes.DefaultConstructorConstraint;

			Assert.Equal(GenericParamAttributes.Covariant | GenericParamAttributes.DefaultConstructorConstraint, genericParam.Flags);
			Assert.Equal(GenericParamAttributes.DefaultConstructorConstraint, genericParam.SpecialConstraint);
			Assert.False(genericParam.HasNoSpecialConstraint);

			genericParam.SpecialConstraint = GenericParamAttributes.NoSpecialConstraint;

			Assert.Equal(GenericParamAttributes.Covariant, genericParam.Flags);
			Assert.True(genericParam.HasNoSpecialConstraint);
		}

		// Found by mutation testing: ToString() is the way the parameter is written in a signature: !N for a
		// parameter of a type, !!N for a parameter of a method, ??N if it has no owner
		[Fact]
		public void ToStringShowsTheKindOfOwnerAndTheNumber() {
			var ofType = new GenericParamUser(1, GenericParamAttributes.NonVariant, "T");
			new TypeDefUser("Ns", "Type").GenericParameters.Add(ofType);
			var ofMethod = new GenericParamUser(2, GenericParamAttributes.NonVariant, "T");
			new MethodDefUser("Method").GenericParameters.Add(ofMethod);
			var noOwner = new GenericParamUser(3, GenericParamAttributes.NonVariant, "T");

			Assert.Equal("!1", ofType.ToString());
			Assert.Equal("!!2", ofMethod.ToString());
			Assert.Equal("??3", noOwner.ToString());
		}

		// Found by mutation testing: the exception says what is wrong and what to do
		[Fact]
		public void ConstraintOfAnotherGenericParamIsRejectedWithAMessage() {
			var first = new GenericParamUser(0, GenericParamAttributes.NonVariant, "T");
			var second = new GenericParamUser(1, GenericParamAttributes.NonVariant, "U");
			var constraint = new GenericParamConstraintUser(new TypeRefUser(null, "Ns", "Constraint"));
			first.GenericParamConstraints.Add(constraint);

			var exception = Assert.Throws<InvalidOperationException>(() => second.GenericParamConstraints.Add(constraint));

			Assert.Contains("Generic param constraint is already owned by another generic param. Set Owner to null first.", exception.Message, StringComparison.Ordinal);
			Assert.Same(first, constraint.Owner);
		}

		// Found by mutation testing: the custom debug infos of a generic parameter and of a constraint are read
		// from the portable PDB
		[Fact]
		public void CustomDebugInfosAreReadFromThePortablePdb() {
			const string source = "public class Holder<T, U> where T : System.IDisposable where U : System.IComparable { }";
			var guid = new Guid("AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE");
			CompiledAssembly written;
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile(source).Image)) {
				module.SetPdbState(new PdbState(module, PdbFileKind.PortablePDB));
				var genericParam = module.Find("Holder`2", isReflectionName: true)!.GenericParameters[1];
				genericParam.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(guid, new byte[] { 1, 2, 3 }));
				genericParam.GenericParamConstraints.Single().CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(guid, new byte[] { 4, 5 }));
				written = RoundTrip.WriteWithPortablePdb(module);
			}

			using (var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!)) {
				var type = module.Find("Holder`2", isReflectionName: true)!;
				Assert.False(type.GenericParameters[0].HasCustomDebugInfos);
				Assert.False(type.GenericParameters[0].GenericParamConstraints.Single().HasCustomDebugInfos);

				var genericParam = type.GenericParameters[1];
				Assert.True(genericParam.HasCustomDebugInfos);
				var info = Assert.IsType<PdbUnknownCustomDebugInfo>(Assert.Single(genericParam.CustomDebugInfos));
				Assert.Equal(guid, info.Guid);
				Assert.Equal(new byte[] { 1, 2, 3 }, info.Data);

				var constraint = genericParam.GenericParamConstraints.Single();
				Assert.True(constraint.HasCustomDebugInfos);
				info = Assert.IsType<PdbUnknownCustomDebugInfo>(Assert.Single(constraint.CustomDebugInfos));
				Assert.Equal(guid, info.Guid);
				Assert.Equal(new byte[] { 4, 5 }, info.Data);
			}
		}

		// Found by mutation testing: if the method lists of the types aren't in order, a method is in the list of two
		// types and the second type gets its own copy of the method. The copy has its own generic parameters, and
		// they have their own constraints: every one of them has the copy as its owner.
		[Fact]
		public void MethodInTheListOfTwoTypesHasItsOwnGenericParamsAndConstraints() {
			const string source = @"
public class First { public void Generic<T>() where T : System.IComparable<T> { } }
public class Second { }
public class Third { }";
			var patcher = new MetadataPatcher(CSharpCompiler.Compile(source).Image);
			uint generic = patcher.FindRow(Table.Method, "Name", "Generic");
			uint first = patcher.FindRow(Table.TypeDef, "Name", "First");
			uint third = patcher.FindRow(Table.TypeDef, "Name", "Third");
			Assert.Equal(generic, patcher.GetCell(Table.TypeDef, first, "MethodList"));
			Assert.Equal(patcher.GetRowCount(Table.TypeDef), third);
			// The methods of the last type now start at Generic, which is still a method of First
			var image = patcher.SetCell(Table.TypeDef, third, "MethodList", generic).ToArray();

			using (var module = ModuleDefMD.Load(image)) {
				var firstMethod = Assert.Single(module.Find("First", isReflectionName: true)!.Methods, a => a.Name == "Generic");
				var thirdType = module.Find("Third", isReflectionName: true)!;
				var thirdMethod = Assert.Single(thirdType.Methods, a => a.Name == "Generic");
				Assert.NotSame(firstMethod, thirdMethod);
				Assert.Same(thirdType, thirdMethod.DeclaringType);

				foreach (var method in new[] { thirdMethod, firstMethod }) {
					var genericParam = Assert.Single(method.GenericParameters);
					Assert.Same(method, genericParam.Owner);
					Assert.Equal("T", genericParam.Name);
					var constraint = Assert.Single(genericParam.GenericParamConstraints);
					Assert.Same(genericParam, constraint.Owner);
					Assert.Equal("System.IComparable`1<T>", constraint.Constraint!.FullName);
				}
				Assert.NotSame(firstMethod.GenericParameters[0], thirdMethod.GenericParameters[0]);
				Assert.NotSame(firstMethod.GenericParameters[0].GenericParamConstraints[0], thirdMethod.GenericParameters[0].GenericParamConstraints[0]);
			}
		}
	}
}
