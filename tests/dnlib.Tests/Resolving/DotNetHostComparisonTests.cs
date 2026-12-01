// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Resolving {
	/// <summary>
	/// The tests are a .NET app. The .NET host gave the runtime the app's assemblies (the trusted platform assemblies)
	/// and the directories of its satellite assemblies; <see cref="DotNetAssemblyResolver"/> must find the same.
	/// </summary>
	public class DotNetHostComparisonTests {
#if NETCOREAPP
		static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

		static string[] GetPaths(string name) {
			var value = AppContext.GetData(name) as string ?? string.Empty;
			return value.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
				.Select(a => Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar)).Distinct(PathComparer).OrderBy(a => a, PathComparer).ToArray();
		}

		static DotNetAssemblyResolver CreateResolverOfThisApp() {
			var app = typeof(DotNetHostComparisonTests).Assembly.Location;
			// The muxer (dotnet dnlib.Tests.dll) uses its own directory, eg. a CI's .NET may not be in the default location
			var coreLibDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
			var root = Path.GetFullPath(Path.Combine(coreLibDir, "..", "..", ".."));
			return new DotNetAssemblyResolver(app, new DotNetAssemblyResolverOptions {
				DotNetRoot = root,
				RuntimeIdentifier = System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier,
			});
		}

		[Fact]
		public void TheAssembliesOfThisAppAreTheAssembliesThatTheHostFound() {
			var expected = GetPaths("TRUSTED_PLATFORM_ASSEMBLIES");
			Assert.NotEmpty(expected);
			var r = CreateResolverOfThisApp();
			var actual = r.AssemblyPaths.Select(a => Path.GetFullPath(a)).Distinct(PathComparer).OrderBy(a => a, PathComparer).ToArray();

			Assert.False(r.IsTargetFrameworkGuess);
			Assert.All(r.Frameworks, a => Assert.True(a.IsRollForwardMatch));
			Assert.Equal(expected, actual);
		}

		[Fact]
		public void TheResourceDirectoriesOfThisAppAreTheDirectoriesThatTheHostFound() {
			var expected = GetPaths("PLATFORM_RESOURCE_ROOTS");
			var actual = CreateResolverOfThisApp().ResourceDirectories.Select(a => Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar))
				.Distinct(PathComparer).OrderBy(a => a, PathComparer).ToArray();
			Assert.Equal(expected, actual);
		}

		// The runtime's own frameworks: the resolved framework is the one this process uses
		[Fact]
		public void TheFrameworkOfThisAppIsTheFrameworkThatRunsIt() {
			var r = CreateResolverOfThisApp();
			var netCoreApp = r.Frameworks.Single(a => a.Name == "Microsoft.NETCore.App");
			Assert.Equal(Path.GetFullPath(Path.GetDirectoryName(typeof(object).Assembly.Location)!).TrimEnd(Path.DirectorySeparatorChar),
				Path.GetFullPath(netCoreApp.Directory).TrimEnd(Path.DirectorySeparatorChar), PathComparer);
			Assert.Same(r.Resolve(new AssemblyRefUser(typeof(object).Assembly.GetName()), null), r.Resolve(new AssemblyRefUser("System.Private.CoreLib"), null));
			Assert.NotNull(r.Resolve(new AssemblyRefUser(typeof(Xunit.Assert).Assembly.GetName()), null));
		}
#endif
	}
}
