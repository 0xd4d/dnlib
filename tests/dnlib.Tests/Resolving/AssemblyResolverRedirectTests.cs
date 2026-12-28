// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using dnlib.DotNet;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Resolving {
	/// <summary>
	/// What <see cref="AssemblyResolver"/> searches for: a reference to a .NET Framework assembly in a CLR 4.0
	/// module is redirected to the version of <see cref="AssemblyResolver.FrameworkRedirectVersion"/>, of the
	/// module's TargetFrameworkAttribute (<see cref="AssemblyResolver.UseTargetFrameworkForFrameworkRedirect"/>),
	/// or of .NET Framework 4.0/4.5. And the <see cref="IAssemblyResolver"/> extension methods that take other
	/// forms of a name.
	/// </summary>
	public class AssemblyResolverRedirectTests {
		const string MicrosoftToken = "b03f5f7f11d50a3a";

		// Remembers the names it was asked to search for, and finds nothing
		sealed class RecordingResolver : AssemblyResolver {
			public readonly List<IAssembly> Searched = [];

			public RecordingResolver() => UseGAC = false;

			protected override IEnumerable<string>? FindAssemblies(IAssembly assembly, ModuleDef? sourceModule, bool matchExactly) {
				Searched.Add(assembly);
				return null;
			}
		}

		static ModuleDefMD CompileWithTargetFramework(string targetFramework) {
			var source = $"[assembly: System.Runtime.Versioning.TargetFramework(\"{targetFramework}\")] public class C {{ }}";
			return ModuleDefMD.Load(CSharpCompiler.Compile(source).Image);
		}

		static AssemblyRefUser SystemRuntime40 => new("System.Runtime", new Version(4, 0, 0, 0), new PublicKeyToken(MicrosoftToken));

		static Version? GetSearchedVersion(Action<RecordingResolver> configure, ModuleDef sourceModule) {
			var resolver = new RecordingResolver();
			configure(resolver);
			Assert.Null(resolver.Resolve(SystemRuntime40, sourceModule));
			return resolver.Searched.First().Version;
		}

		static Version? Expected(FrameworkRedirectVersion version) {
			Assert.True(FrameworkRedirect.TryApplyFrameworkRedirect(SystemRuntime40, version, out var redirected));
			return redirected.Version;
		}

		const string SilverlightPlatformToken = "7cec85d7bea7798e";
		const string SilverlightToken = "31bf3856ad364e35";
		const string CompactFrameworkToken = "969db8053d3322ac";

		static AssemblyRefUser CreateReference(string name, string version, string? token, bool retargetable, string culture = "") {
			var reference = new AssemblyRefUser(name, new Version(version), token is null ? null : new PublicKeyToken(token), culture);
			reference.IsRetargetable = retargetable;
			return reference;
		}

		static string GetSearchedName(IAssembly reference, ModuleDef? sourceModule) {
			var resolver = new RecordingResolver();
			Assert.Null(resolver.Resolve(reference, sourceModule));
			return resolver.Searched.First().FullNameToken;
		}

		// The CLR of .NET Framework 4 loads the assembly of .NET Framework for a reference to an assembly of another
		// framework: a reference with the Retargetable flag (a portable library's mscorlib 2.0.5.0, .NET Compact
		// Framework), and a few Silverlight assemblies without the flag. ClrAssemblyBindingRuleTests asks the runtime.
		// Fixed in this commit: the reference's assembly was searched for.
		[Theory]
		[InlineData("mscorlib", "2.0.5.0", SilverlightPlatformToken, true, "mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089")]
		[InlineData("System.Core", "2.0.5.0", SilverlightPlatformToken, true, "System.Core, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089")]
		[InlineData("System.Net", "2.0.5.0", SilverlightPlatformToken, true, "System.Net, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a")]
		[InlineData("System.Xml.Linq", "5.0.5.0", SilverlightToken, true, "System.Xml.Linq, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089")]
		// The name changes too
		[InlineData("System.Data.SqlClient", "3.5.0.0", CompactFrameworkToken, true, "System.Data, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089")]
		[InlineData("System.Windows.Forms.DataGrid", "1.0.5000.0", CompactFrameworkToken, true, "System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089")]
		[InlineData("Microsoft.VisualBasic", "8.0.0.0", CompactFrameworkToken, true, "Microsoft.VisualBasic, Version=10.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a")]
		// A version, a token or a name that the CLR doesn't know, a culture, no token: it's still the same reference
		[InlineData("System.Core", "2.0.4.0", SilverlightPlatformToken, true, "System.Core, Version=2.0.4.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e, Retargetable=Yes")]
		[InlineData("System", "2.0.11.0", CompactFrameworkToken, true, "System, Version=2.0.11.0, Culture=neutral, PublicKeyToken=969db8053d3322ac, Retargetable=Yes")]
		[InlineData("System.Xml.Linq", "2.0.5.0", SilverlightPlatformToken, true, "System.Xml.Linq, Version=2.0.5.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e, Retargetable=Yes")]
		[InlineData("System.Runtime", "4.0.0.0", MicrosoftToken, true, "System.Runtime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a, Retargetable=Yes")]
		[InlineData("System.Core", "2.0.5.0", null, true, "System.Core, Version=2.0.5.0, Culture=neutral, PublicKeyToken=null, Retargetable=Yes")]
		// Without the flag: System, System.Core, Microsoft.VisualBasic and System.ComponentModel.Composition of
		// Silverlight, versions 2.0.0.0-5.9.0.0
		[InlineData("System", "2.0.5.0", SilverlightPlatformToken, false, "System, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089")]
		[InlineData("System.Core", "5.9.0.0", SilverlightPlatformToken, false, "System.Core, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089")]
		[InlineData("Microsoft.VisualBasic", "2.0.5.0", SilverlightToken, false, "Microsoft.VisualBasic, Version=10.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a")]
		[InlineData("System.ComponentModel.Composition", "2.0.5.0", SilverlightToken, false, "System.ComponentModel.Composition, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089")]
		[InlineData("System.Core", "5.9.0.1", SilverlightPlatformToken, false, "System.Core, Version=5.9.0.1, Culture=neutral, PublicKeyToken=7cec85d7bea7798e")]
		[InlineData("System.Core", "1.9.0.0", SilverlightPlatformToken, false, "System.Core, Version=1.9.0.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e")]
		[InlineData("System.Core", "2.0.5.0", SilverlightToken, false, "System.Core, Version=2.0.5.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35")]
		[InlineData("System.Xml", "2.0.5.0", SilverlightPlatformToken, false, "System.Xml, Version=2.0.5.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e")]
		[InlineData("System", "2.0.0.0", CompactFrameworkToken, false, "System, Version=2.0.0.0, Culture=neutral, PublicKeyToken=969db8053d3322ac")]
		public void ReferenceToAnAssemblyOfAnotherFrameworkIsAReferenceToTheAssemblyOfNetFramework(string name, string version, string? token, bool retargetable, string expected) =>
			Assert.Equal(expected, GetSearchedName(CreateReference(name, version, token, retargetable), sourceModule: null));

		// .NET Framework's assembly, then the original reference with and without the flag. Nothing is searched for twice.
		[Theory]
		[InlineData("2.0.5.0", SilverlightPlatformToken, true, new[] { "4.0.0.0", "2.0.5.0, Retargetable", "2.0.5.0" })]
		[InlineData("2.0.5.0", SilverlightPlatformToken, false, new[] { "4.0.0.0", "2.0.5.0" })]
		// Not a reference to an assembly of another framework
		[InlineData("4.0.0.0", "b77a5c561934e089", false, new[] { "4.0.0.0" })]
		[InlineData("2.0.4.0", SilverlightPlatformToken, true, new[] { "2.0.4.0, Retargetable" })]
		public void ReferenceThatIsNotFoundIsSearchedForOnce(string version, string token, bool retargetable, string[] expected) {
			var resolver = new RecordingResolver { FindExactMatch = true };
			for (int i = 0; i < 2; i++) {
				Assert.Null(resolver.Resolve(CreateReference("System.Core", version, token, retargetable), sourceModule: null));
				Assert.Equal(expected, resolver.Searched.Select(a => a.Version + ((a.Attributes & AssemblyAttributes.Retargetable) != 0 ? ", Retargetable" : "")));
			}
		}

		[Fact]
		public void ReferenceWithACultureIsNotAReferenceToAnAssemblyOfAnotherFramework() =>
			Assert.Equal("System.Core, Version=2.0.5.0, Culture=de, PublicKeyToken=7cec85d7bea7798e, Retargetable=Yes",
				GetSearchedName(CreateReference("System.Core", "2.0.5.0", SilverlightPlatformToken, retargetable: true, culture: "de"), sourceModule: null));

		// The CLR has one mscorlib: every reference with that name is a reference to it
		[Theory]
		[InlineData("mscorlib", "2.0.5.0", SilverlightPlatformToken, false, "")]
		[InlineData("mscorlib", "9.9.9.9", "0102030405060708", false, "")]
		[InlineData("MSCORLIB", "1.0.0.0", null, true, "")]
		[InlineData("mscorlib", "4.0.0.0", "b77a5c561934e089", false, "de")]
		public void ReferenceToMscorlibIsAReferenceToTheMscorlibOfTheModulesClr(string name, string version, string? token, bool retargetable, string culture) {
			var reference = CreateReference(name, version, token, retargetable, culture);
			using (var clr4 = CompileWithTargetFramework(".NETFramework,Version=v4.8"))
				Assert.Equal(name + ", Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", GetSearchedName(reference, clr4));

			var clr2 = new ModuleDefUser("clr2.dll") { RuntimeVersion = dnlib.DotNet.MD.MDHeaderRuntimeVersion.MS_CLR_20 };
			Assert.Equal(name + ", Version=2.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", GetSearchedName(reference, clr2));
		}

		// A module of Silverlight, Windows Phone or Xamarin references its framework's own mscorlib (2.0.5.0, no
		// Retargetable flag). The CLR of .NET Framework doesn't run it, and its references are references to the
		// assemblies of its framework (eg. next to the module). A portable library's references have the flag.
		// Fixed before this was released: they were redirected to the assemblies of .NET Framework.
		[Theory]
		[InlineData(false, false)]
		[InlineData(true, true)]
		public void ReferencesOfAModuleOfAnotherFrameworkAreNotRedirected(bool corLibIsRetargetable, bool expectedRedirected) {
			var corLib = CreateReference("mscorlib", "2.0.5.0", SilverlightPlatformToken, corLibIsRetargetable);
			var module = new ModuleDefUser("other.dll", null, corLib) { RuntimeVersion = dnlib.DotNet.MD.MDHeaderRuntimeVersion.MS_CLR_40 };
			new AssemblyDefUser("Other", new Version(1, 0, 0, 0)).Modules.Add(module);

			foreach (var name in new[] { "mscorlib", "System", "System.Core" }) {
				var reference = CreateReference(name, "2.0.5.0", SilverlightPlatformToken, corLibIsRetargetable);
				string expected = expectedRedirected ? name + ", Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" : name + ", Version=2.0.5.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e";
				Assert.Equal(expected, GetSearchedName(reference, module));
			}
			// Never redirected: it's not in the CLR's table
			Assert.Equal("System.Xml, Version=2.0.5.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e",
				GetSearchedName(CreateReference("System.Xml", "2.0.5.0", SilverlightPlatformToken, false), module));
		}

		// The TargetFrameworkAttribute says what the module is compiled for
		[Theory]
		[InlineData(".NETFramework,Version=v4.5", true)]
		[InlineData(".NETPortable,Version=v4.0,Profile=Profile136", true)]
		[InlineData(".NETStandard,Version=v2.0", true)]
		[InlineData("Silverlight,Version=v5.0", false)]
		[InlineData("WindowsPhone,Version=v8.0", false)]
		[InlineData("MonoAndroid,Version=v9.0", false)]
		[InlineData("Xamarin.iOS,Version=v1.0", false)]
		[InlineData(".NETCore,Version=v4.5", false)]
		[InlineData(".NETCoreApp,Version=v8.0", false)]
		public void ReferencesOfAModuleWithATargetFrameworkOfAnotherFrameworkAreNotRedirected(string targetFramework, bool expectedRedirected) {
			using var module = CompileWithTargetFramework(targetFramework);
			Assert.Equal(expectedRedirected, FrameworkRetarget.IsModuleOfNetFramework(module));
			var reference = CreateReference("System.Core", "2.0.5.0", SilverlightPlatformToken, retargetable: false);
			string expected = expectedRedirected ? "System.Core, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" : "System.Core, Version=2.0.5.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e";
			Assert.Equal(expected, GetSearchedName(reference, module));
		}

		// The references that almost all modules have aren't checked further
		[Theory]
		[InlineData("mscorlib", "4.0.0.0", "b77a5c561934e089", false, false)]
		[InlineData("System", "4.0.0.0", "b77a5c561934e089", false, false)]
		[InlineData("System.Core", "3.5.0.0", "b77a5c561934e089", false, false)]
		[InlineData("System.Xml", "4.0.0.0", "b77a5c561934e089", false, false)]
		[InlineData("Other", "1.0.0.0", "7cec85d7bea7798e", false, false)]
		[InlineData("System.Core", "4.0.0.0", "b03f5f7f11d50a3a", false, false)]
		[InlineData("System.Core", "4.0.0.0", null, false, false)]
		[InlineData("System.Core", "2.0.5.0", "7cec85d7bea7798e", false, true)]
		[InlineData("Microsoft.VisualBasic", "2.0.5.0", "31bf3856ad364e35", false, true)]
		[InlineData("mscorlib", "2.0.5.0", "7cec85d7bea7798e", false, true)]
		[InlineData("mscorlib", "4.0.0.0", null, false, true)]
		[InlineData("Other", "1.0.0.0", null, true, true)]
		public void IsCandidate_is_false_for_references_to_assemblies_of_NetFramework(string name, string version, string? token, bool retargetable, bool expected) =>
			Assert.Equal(expected, FrameworkRetarget.IsCandidate(CreateReference(name, version, token, retargetable)));

		// The CLR 2.0 doesn't know portable libraries, and .NET has no such redirects
		[Fact]
		public void OnlyAModuleOfNetFramework4HasReferencesOfPortableLibraries() {
			var portable = CreateReference("System.Core", "2.0.5.0", SilverlightPlatformToken, retargetable: true);
			var silverlight = CreateReference("System.Core", "2.0.5.0", SilverlightPlatformToken, retargetable: false);
			var compactFramework = CreateReference("System", "2.0.0.0", CompactFrameworkToken, retargetable: true);
			const string portableName = "System.Core, Version=2.0.5.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e, Retargetable=Yes";
			const string silverlightName = "System.Core, Version=2.0.5.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e";

			var clr2 = new ModuleDefUser("clr2.dll") { RuntimeVersion = dnlib.DotNet.MD.MDHeaderRuntimeVersion.MS_CLR_20 };
			Assert.Equal(portableName, GetSearchedName(portable, clr2));
			Assert.Equal(silverlightName, GetSearchedName(silverlight, clr2));
			// The assembly of .NET Framework, and the CLR 2.0 has version 2.0.0.0 of it
			Assert.Equal("System, Version=2.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", GetSearchedName(compactFramework, clr2));

			using (var dotNet = CompileWithTargetFramework(".NETCoreApp,Version=v8.0")) {
				Assert.Equal(portableName, GetSearchedName(portable, dotNet));
				Assert.Equal(silverlightName, GetSearchedName(silverlight, dotNet));
				Assert.Equal("System, Version=2.0.0.0, Culture=neutral, PublicKeyToken=969db8053d3322ac, Retargetable=Yes", GetSearchedName(compactFramework, dotNet));
			}

			using var clr4 = CompileWithTargetFramework(".NETFramework,Version=v4.8");
			Assert.Equal("System.Core, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", GetSearchedName(portable, clr4));
			Assert.Equal("System.Core, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", GetSearchedName(silverlight, clr4));
		}

		// A process has one CLR: an assembly that was built for an older one gets the assemblies of the application's CLR.
		// Without an application, the module's CLR decides.
		// Fixed in this commit: the module's CLR always decided, and nothing was redirected in a CLR 1.x module.
		[Theory]
		[InlineData(null, "v4.0.30319", "4.0.0.0")]
		[InlineData(null, "v2.0.50727", "2.0.0.0")]
		[InlineData(null, "v1.1.4322", "1.0.5000.0")]
		[InlineData("v4.0.30319", "v4.0.30319", "4.0.0.0")]
		[InlineData("v4.0.30319", "v2.0.50727", "4.0.0.0")]
		[InlineData("v4.0.30319", "v1.1.4322", "4.0.0.0")]
		[InlineData("v4.0.30319", "v1.0.3705", "4.0.0.0")]
		[InlineData("v2.0.50727", "v2.0.50727", "2.0.0.0")]
		[InlineData("v2.0.50727", "v1.1.4322", "2.0.0.0")]
		// It can't be loaded by CLR 2.0, so the application runs on CLR 4.0
		[InlineData("v2.0.50727", "v4.0.30319", "4.0.0.0")]
		[InlineData("v1.1.4322", "v2.0.50727", "2.0.0.0")]
		[InlineData("v1.1.4322", "v1.1.4322", "1.0.5000.0")]
		public void TheClrOfTheApplicationDecidesWhichVersionIsUsed(string? appRuntimeVersion, string runtimeVersion, string expectedVersion) {
			using var directory = new TempDirectory();
			var module = new ModuleDefUser("lib.dll") { RuntimeVersion = runtimeVersion };
			new AssemblyDefUser("lib", new Version(1, 0, 0, 0)).Modules.Add(module);
			var resolver = new RecordingResolver();
			if (appRuntimeVersion is not null) {
				var app = new ModuleDefUser("app.exe") { Kind = ModuleKind.Console, RuntimeVersion = appRuntimeVersion };
				new AssemblyDefUser("app", new Version(1, 0, 0, 0)).Modules.Add(app);
				var appFile = directory.GetPath("app.exe");
				app.Write(appFile);
				resolver.SetApplication(appFile);
			}

			Assert.Null(resolver.Resolve(CreateReference("System", "1.0.5000.0", "b77a5c561934e089", retargetable: false), module));
			Assert.Equal(new Version(expectedVersion), resolver.Searched.First().Version);

			// A reference to an assembly of another framework
			resolver.Searched.Clear();
			Assert.Null(resolver.Resolve(CreateReference("System.Core", "2.0.5.0", SilverlightPlatformToken, retargetable: true), module));
			Assert.Equal(new Version(expectedVersion == "4.0.0.0" ? "4.0.0.0" : "2.0.5.0"), resolver.Searched.First().Version);
		}

		// The CLR redirects the versions 0.0.0.0 - major.minor.65535.65535 of the version in .NET Framework 4.8.1 (3.5 if it's
		// CLR 2.0). An application has newer versions in its own directory.
		// Fixed in this commit: newer versions were redirected to the older one of .NET Framework
		[Theory]
		[InlineData("v4.0.30319", "Microsoft.Build.Framework", "15.1.0.0", MicrosoftToken, "15.1.0.0")]
		[InlineData("v4.0.30319", "Microsoft.Build.Framework", "4.0.9.9", MicrosoftToken, "4.0.0.0")]
		[InlineData("v4.0.30319", "Microsoft.Build.Framework", "4.1.0.0", MicrosoftToken, "4.1.0.0")]
		[InlineData("v4.0.30319", "System.Net.Http", "4.2.65534.65534", MicrosoftToken, "4.0.0.0")]
		[InlineData("v4.0.30319", "System.Net.Http", "4.3.0.0", MicrosoftToken, "4.3.0.0")]
		[InlineData("v4.0.30319", "System", "65535.65535.65535.65535", "b77a5c561934e089", "4.0.0.0")]
		[InlineData("v4.0.30319", "mscorlib", "5.0.0.0", "b77a5c561934e089", "4.0.0.0")]
		[InlineData("v2.0.50727", "System", "2.0.9.0", "b77a5c561934e089", "2.0.0.0")]
		[InlineData("v2.0.50727", "System", "4.0.0.0", "b77a5c561934e089", "4.0.0.0")]
		[InlineData("v2.0.50727", "Microsoft.VisualBasic", "8.0.9.0", MicrosoftToken, "8.0.0.0")]
		[InlineData("v2.0.50727", "mscorlib", "4.0.0.0", "b77a5c561934e089", "2.0.0.0")]
		public void ANewerVersionThanDotNetFrameworksIsNotRedirected(string runtimeVersion, string name, string version, string token, string expectedVersion) {
			var module = new ModuleDefUser("lib.dll") { RuntimeVersion = runtimeVersion };
			new AssemblyDefUser("lib", new Version(1, 0, 0, 0)).Modules.Add(module);
			foreach (var frameworkRedirectVersion in runtimeVersion[1] == '4' ? new FrameworkRedirectVersion?[] { null, FrameworkRedirectVersion.Net40 } : [null]) {
				var resolver = new RecordingResolver { FrameworkRedirectVersion = frameworkRedirectVersion };
				Assert.Null(resolver.Resolve(CreateReference(name, version, token, retargetable: false), module));
				Assert.Equal(new Version(expectedVersion), resolver.Searched.First().Version);
			}
		}

		// .NET has no framework redirects, whatever the application is
		[Fact]
		public void TheClrOfTheApplicationIsNotUsedForADotNetModule() {
			using var directory = new TempDirectory();
			var app = new ModuleDefUser("app.exe") { Kind = ModuleKind.Console, RuntimeVersion = dnlib.DotNet.MD.MDHeaderRuntimeVersion.MS_CLR_40 };
			new AssemblyDefUser("app", new Version(1, 0, 0, 0)).Modules.Add(app);
			app.Write(directory.GetPath("app.exe"));

			using var module = CompileWithTargetFramework(".NETCoreApp,Version=v8.0");
			var resolver = new RecordingResolver();
			resolver.SetApplication(directory.GetPath("app.exe"));
			Assert.Null(resolver.Resolve(CreateReference("System", "1.0.5000.0", "b77a5c561934e089", retargetable: false), module));
			Assert.Equal(new Version(1, 0, 5000, 0), resolver.Searched.First().Version);
		}

		[Fact]
		public void TheFrameworkRedirectVersionIsUsedIfItIsSet() {
			using var module = CompileWithTargetFramework(".NETFramework,Version=v4.5");
			var version = GetSearchedVersion(a => a.FrameworkRedirectVersion = FrameworkRedirectVersion.Net48, module);

			Assert.Equal(Expected(FrameworkRedirectVersion.Net48), version);
			Assert.NotEqual(Expected(FrameworkRedirectVersion.Net45), version);
		}

		// A version older than 4.0 doesn't fit a CLR 4.0 module, the module's runtime version is used instead
		[Fact]
		public void AFrameworkRedirectVersionOlderThan40IsIgnored() {
			using var module = CompileWithTargetFramework(".NETFramework,Version=v4.8");
			var withNet35 = GetSearchedVersion(a => a.FrameworkRedirectVersion = FrameworkRedirectVersion.Net35, module);
			var withoutVersion = GetSearchedVersion(a => { }, module);

			Assert.Equal(withoutVersion, withNet35);
			Assert.NotEqual(Expected(FrameworkRedirectVersion.Net48), withNet35);
		}

		[Fact]
		public void TheTargetFrameworkIsUsedIfTheResolverIsToldTo() {
			using var module = CompileWithTargetFramework(".NETFramework,Version=v4.8");
			var resolver = new RecordingResolver();
			Assert.Null(resolver.FrameworkRedirectVersion);
			Assert.False(resolver.UseTargetFrameworkForFrameworkRedirect);

			var version = GetSearchedVersion(a => a.UseTargetFrameworkForFrameworkRedirect = true, module);

			Assert.Equal(Expected(FrameworkRedirectVersion.Net48), version);
			Assert.NotEqual(GetSearchedVersion(a => { }, module), version);
		}

		// The target framework of a .NET Core module isn't a .NET Framework version
		[Fact]
		public void ATargetFrameworkThatIsNotNetFrameworkIsIgnored() {
			using var module = CompileWithTargetFramework(".NETCoreApp,Version=v8.0");
			module.RuntimeVersion = dnlib.DotNet.MD.MDHeaderRuntimeVersion.MS_CLR_40;

			var version = GetSearchedVersion(a => a.UseTargetFrameworkForFrameworkRedirect = true, module);

			Assert.Equal(GetSearchedVersion(a => { }, module), version);
		}

		// Without a TargetFrameworkAttribute, the version of System.Runtime decides: .NET Standard 1.3 has 4.0.20.0, .NET Core 1.0 has 4.1.0.0
		[Theory]
		[InlineData("4.0.20.0", "4.0.0.0")]
		[InlineData("4.1.0.0", "4.1.0.0")]
		[InlineData("0.0.0.0", "0.0.0.0")]
		public void AReferenceOfALibraryWithoutATargetFrameworkIsRedirectedIfItIsNotADotNetLibrary(string version, string expectedVersion) {
			var reference = new AssemblyRefUser("System.Runtime", new Version(version), new PublicKeyToken(MicrosoftToken));
			var module = new ModuleDefUser("lib.dll", null, reference) { RuntimeVersion = dnlib.DotNet.MD.MDHeaderRuntimeVersion.MS_CLR_40 };
			new AssemblyDefUser("Lib", new Version(1, 0, 0, 0)).Modules.Add(module);

			var resolver = new RecordingResolver();
			Assert.Null(resolver.Resolve(reference, module));
			Assert.Equal(expectedVersion, resolver.Searched.First().Version.ToString());
			IAssembly assembly = reference;
			FrameworkRedirect.ApplyFrameworkRedirect(ref assembly, module);
			Assert.Equal(expectedVersion, assembly.Version.ToString());
		}

		// .NET has no framework redirects: a reference in a .NET module (it's also a CLR 4.0 module) is searched as it is,
		// eg. System.Runtime 8.0 isn't "redirected" to .NET Framework's older System.Runtime version
		[Theory]
		[InlineData(4)]
		[InlineData(8)]
		public void AReferenceInADotNetModuleIsNotRedirected(int major) {
			using var module = CompileWithTargetFramework(".NETCoreApp,Version=v8.0");
			var reference = new AssemblyRefUser("System.Runtime", new Version(major, 0, 0, 0), new PublicKeyToken(MicrosoftToken));
			foreach (var configure in new Action<RecordingResolver>[] {
					a => { },
					a => a.FrameworkRedirectVersion = FrameworkRedirectVersion.Net48,
					a => a.UseTargetFrameworkForFrameworkRedirect = true,
				}) {
				var resolver = new RecordingResolver();
				configure(resolver);
				Assert.Null(resolver.Resolve(reference, module));
				Assert.Equal(new Version(major, 0, 0, 0), resolver.Searched.First().Version);
			}

			Assert.False(FrameworkRedirect.TryApplyFrameworkRedirect(reference, module, out _));
			IAssembly asm = reference;
			FrameworkRedirect.ApplyFrameworkRedirect(ref asm, module);
			Assert.Same(reference, asm);
		}

		// A .NET Standard library can run on .NET Framework, its references are redirected like before
		[Fact]
		public void AReferenceInANetStandardModuleIsRedirected() {
			using var module = CompileWithTargetFramework(".NETStandard,Version=v2.0");
			var version = GetSearchedVersion(a => a.FrameworkRedirectVersion = FrameworkRedirectVersion.Net48, module);

			Assert.Equal(Expected(FrameworkRedirectVersion.Net48), version);
		}

		[Fact]
		public void NothingIsRedirectedIfRedirectsAreDisabled() {
			using var module = CompileWithTargetFramework(".NETFramework,Version=v4.8");
			var version = GetSearchedVersion(a => { a.EnableFrameworkRedirect = false; a.FrameworkRedirectVersion = FrameworkRedirectVersion.Net48; }, module);

			Assert.Equal(new Version(4, 0, 0, 0), version);
		}

		static AssemblyResolver CreateResolverWithCachedAssembly(out AssemblyDefUser assembly) {
			var resolver = new AssemblyResolver { UseGAC = false };
			assembly = new AssemblyDefUser("DnlibTestCached", new Version(1, 2, 3, 4));
			assembly.Modules.Add(new ModuleDefUser("DnlibTestCached.dll"));
			Assert.True(resolver.AddToCache(assembly));
			return resolver;
		}

		// System.Reflection.AssemblyName and a full name string are other forms of a reference
		[Fact]
		public void AnAssemblyNameOrAFullNameIsResolved() {
			var resolver = CreateResolverWithCachedAssembly(out var assembly);
			var assemblyName = new System.Reflection.AssemblyName("DnlibTestCached, Version=1.2.3.4");

			Assert.Same(assembly, resolver.Resolve(assemblyName, null));
			Assert.Same(assembly, resolver.Resolve("DnlibTestCached, Version=1.2.3.4", null));
			Assert.Same(assembly, resolver.ResolveOrThrow(assemblyName, null));
			Assert.Same(assembly, resolver.ResolveOrThrow("DnlibTestCached, Version=1.2.3.4", null));
			Assert.Same(assembly, resolver.ResolveOrThrow(new AssemblyRefUser(assembly), null));
			Assert.Null(resolver.Resolve((System.Reflection.AssemblyName?)null, null));
			Assert.Null(resolver.Resolve((string?)null, null));
			Assert.Null(resolver.ResolveOrThrow((System.Reflection.AssemblyName?)null, null));
			Assert.Null(resolver.ResolveOrThrow((string?)null, null));
			Assert.Null(resolver.ResolveOrThrow((IAssembly?)null, null));
#pragma warning disable CS0618 // Obsolete: the old names of the OrThrow methods
			Assert.Same(assembly, resolver.ResolveThrow(new AssemblyRefUser(assembly), null));
			Assert.Same(assembly, resolver.ResolveThrow(assemblyName, null));
			Assert.Same(assembly, resolver.ResolveThrow("DnlibTestCached, Version=1.2.3.4", null));
#pragma warning restore CS0618
		}

		[Fact]
		public void TheOrThrowMethodsThrowIfTheAssemblyIsNotFound() {
			var resolver = CreateResolverWithCachedAssembly(out _);

			var e1 = Assert.Throws<AssemblyResolveException>(() => resolver.ResolveOrThrow(new AssemblyRefUser("DnlibTestMissing"), null));
			var e2 = Assert.Throws<AssemblyResolveException>(() => resolver.ResolveOrThrow(new System.Reflection.AssemblyName("DnlibTestMissing"), null));
			var e3 = Assert.Throws<AssemblyResolveException>(() => resolver.ResolveOrThrow("DnlibTestMissing", null));

			Assert.Contains("DnlibTestMissing", e1.Message, StringComparison.Ordinal);
			Assert.Contains("DnlibTestMissing", e2.Message, StringComparison.Ordinal);
			Assert.Contains("DnlibTestMissing", e3.Message, StringComparison.Ordinal);
		}

		[Fact]
		public void AModuleRemovesItsAssemblyFromTheCache() {
			var resolver = CreateResolverWithCachedAssembly(out var assembly);

			Assert.False(resolver.Remove((ModuleDef?)null));
			Assert.False(resolver.Remove((AssemblyDef?)null));
			Assert.True(resolver.Remove(assembly.ManifestModule));

			Assert.Null(resolver.Resolve(new AssemblyRefUser(assembly), null));
		}

		// With FindExactMatch, only the assembly's own name is in the cache
		[Fact]
		public void AnAssemblyIsRemovedIfOnlyExactMatchesAreFound() {
			var resolver = CreateResolverWithCachedAssembly(out var assembly);
			resolver.FindExactMatch = true;

			Assert.True(resolver.Remove(assembly));
			Assert.False(resolver.Remove(assembly));
		}
	}
}
