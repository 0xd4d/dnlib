// dnlib: See LICENSE.txt for more info

#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.IO;
using dnlib.DotNet;
using dnlib.DotNet.DotNetHost;
using Xunit;

namespace dnlib.Tests.Importing {
	/// <summary>
	/// dnlib must not search for assemblies that the runtime doesn't have (eg. System.Private.CoreLib if it's .NET Framework or
	/// Mono): that raises <see cref="AppDomain.AssemblyResolve"/>, and the program's handler doesn't expect it.
	/// </summary>
	public class AssemblyResolveEventTests {
		public class Generic<T> {
			public T Value = default!;
			public volatile int Counter;
			public T Method(ref int a, T[] b, List<Dictionary<string, T>> c) => b[0];
		}

		// dnlib only searches for a type once per AppDomain, and the other tests use the same code
		sealed class Runner : MarshalByRefObject {
			public string Run() {
				var names = new List<string>();
				AppDomain.CurrentDomain.AssemblyResolve += (sender, e) => {
					names.Add(e.Name);
					return null;
				};
				using var module = ModuleDefMD.Load(typeof(Runner).Assembly.Location);
				var importer = new Importer(module);
				var comparer = new SigComparer();
				foreach (var type in new[] { typeof(Generic<>), typeof(Generic<int>), typeof(string), typeof(int[,]) }) {
					comparer.Equals(importer.ImportAsTypeSig(type), type);
					foreach (var field in type.GetFields())
						importer.Import(field);
					foreach (var method in type.GetMethods())
						comparer.Equals(importer.Import(method), method);
				}
				module.Write(new MemoryStream());
				HostEnvironment.GetOSArchitecture(null);
				return string.Join("; ", names);
			}
		}

		[Fact]
		public void NoAssemblyIsSearched() {
			var domain = AppDomain.CreateDomain(nameof(AssemblyResolveEventTests), null, AppDomain.CurrentDomain.SetupInformation);
			try {
				var runner = (Runner)domain.CreateInstanceFromAndUnwrap(typeof(Runner).Assembly.Location, typeof(Runner).FullName);
				Assert.Equal(string.Empty, runner.Run());
			}
			finally {
				AppDomain.Unload(domain);
			}
		}
	}
}
#endif
