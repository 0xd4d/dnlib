// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;

namespace dnlib.DotNet {
	/// <summary>
	/// The CLR of .NET Framework 4 loads another assembly for some assembly references:
	/// <br/>
	/// - A reference with the Retargetable flag (<see cref="AssemblyAttributes.Retargetable"/>) to an assembly of
	/// another framework (.NET Compact Framework, Silverlight, a portable library's <c>mscorlib</c> 2.0.5.0) is a
	/// reference to the assembly of .NET Framework. The name, the public key token and the version can change.
	/// <br/>
	/// - A reference without that flag to a few Silverlight assemblies (<c>System</c>, <c>System.Core</c>, ...) is a
	/// reference to the assembly of .NET Framework too ("portability"), unless the application's config file turns
	/// it off (<c>&lt;supportPortability&gt;</c>).
	/// <br/>
	/// </summary>
	static class FrameworkRetarget {
		const string EcmaToken = "b77a5c561934e089";
		const string MicrosoftToken = "b03f5f7f11d50a3a";

		sealed class Entry {
			public readonly Version Lowest;
			// null if only the lowest version is redirected
			public readonly Version? Highest;
			public readonly string? NewName;
			public readonly PublicKeyToken NewPublicKeyToken;
			public readonly Version NewVersion;
			// A redirect of a portable library's reference (.NET Framework 4 and later)
			public readonly bool IsPortable;

			public Entry(string lowest, string? highest, string? newName, string newPublicKeyToken, string newVersion, bool isPortable) {
				Lowest = new Version(lowest);
				Highest = highest is null ? null : new Version(highest);
				NewName = newName;
				NewPublicKeyToken = new PublicKeyToken(newPublicKeyToken);
				NewVersion = new Version(newVersion);
				IsPortable = isPortable;
			}
		}

		// Created when the first reference with the Retargetable flag is resolved: most programs have none
		static class Table {
			// Key is the name and the public key token: "name, token"
			internal static readonly Dictionary<string, List<Entry>> Entries = Create();

			static void Add(Dictionary<string, List<Entry>> d, string name, string publicKeyToken, string lowest, string? highest, string? newName, string newPublicKeyToken, string newVersion, bool isPortable) {
				var key = GetKey(name, publicKeyToken);
				if (!d.TryGetValue(key, out var list))
					d.Add(key, list = new List<Entry>());
				list.Add(new Entry(lowest, highest, newName, newPublicKeyToken, newVersion, isPortable));
			}

			static Dictionary<string, List<Entry>> Create() {
				var d = new Dictionary<string, List<Entry>>(StringComparer.OrdinalIgnoreCase);
				Add(d, "System", "b77a5c561934e089", "1.0.0.0", null, null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Xml", "b77a5c561934e089", "1.0.0.0", null, null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System", "1c9e259686f921e0", "1.0.5000.0", null, null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System", "5fd57c543a9c0247", "1.0.5000.0", null, null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Drawing", "5fd57c543a9c0247", "1.0.5000.0", null, null, "b03f5f7f11d50a3a", "4.0.0.0", false);
				Add(d, "System.Web.Services", "5fd57c543a9c0247", "1.0.5000.0", null, null, "b03f5f7f11d50a3a", "4.0.0.0", false);
				Add(d, "System.Windows.Forms", "5fd57c543a9c0247", "1.0.5000.0", null, null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Xml", "5fd57c543a9c0247", "1.0.5000.0", null, null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System", "969db8053d3322ac", "1.0.5000.0", null, null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Data", "969db8053d3322ac", "1.0.5000.0", null, null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Drawing", "969db8053d3322ac", "1.0.5000.0", null, null, "b03f5f7f11d50a3a", "4.0.0.0", false);
				Add(d, "System.Web.Services", "969db8053d3322ac", "1.0.5000.0", null, null, "b03f5f7f11d50a3a", "4.0.0.0", false);
				Add(d, "System.Windows.Forms", "969db8053d3322ac", "1.0.5000.0", null, null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Xml", "969db8053d3322ac", "1.0.5000.0", null, null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "Microsoft.VisualBasic", "969db8053d3322ac", "7.0.5000.0", null, null, "b03f5f7f11d50a3a", "10.0.0.0", false);
				Add(d, "System", "1c9e259686f921e0", "1.0.5500.0", null, null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System", "5fd57c543a9c0247", "1.0.5500.0", null, null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Drawing", "5fd57c543a9c0247", "1.0.5500.0", null, null, "b03f5f7f11d50a3a", "4.0.0.0", false);
				Add(d, "System.Web.Services", "5fd57c543a9c0247", "1.0.5500.0", null, null, "b03f5f7f11d50a3a", "4.0.0.0", false);
				Add(d, "System.Windows.Forms", "5fd57c543a9c0247", "1.0.5500.0", null, null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Xml", "5fd57c543a9c0247", "1.0.5500.0", null, null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System", "969db8053d3322ac", "1.0.5500.0", null, null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Data", "969db8053d3322ac", "1.0.5500.0", null, null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Drawing", "969db8053d3322ac", "1.0.5500.0", null, null, "b03f5f7f11d50a3a", "4.0.0.0", false);
				Add(d, "System.Web.Services", "969db8053d3322ac", "1.0.5500.0", null, null, "b03f5f7f11d50a3a", "4.0.0.0", false);
				Add(d, "System.Windows.Forms", "969db8053d3322ac", "1.0.5500.0", null, null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Xml", "969db8053d3322ac", "1.0.5500.0", null, null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "Microsoft.VisualBasic", "969db8053d3322ac", "7.0.5500.0", null, null, "b03f5f7f11d50a3a", "10.0.0.0", false);
				Add(d, "Microsoft.WindowsCE.Forms", "1c9e259686f921e0", "1.0.5000.0", null, null, "969db8053d3322ac", "4.0.0.0", false);
				Add(d, "Microsoft.WindowsCE.Forms", "1c9e259686f921e0", "1.0.5500.0", null, null, "969db8053d3322ac", "4.0.0.0", false);
				Add(d, "Microsoft.WindowsCE.Forms", "5fd57c543a9c0247", "1.0.5000.0", null, null, "969db8053d3322ac", "4.0.0.0", false);
				Add(d, "Microsoft.WindowsCE.Forms", "5fd57c543a9c0247", "1.0.5500.0", null, null, "969db8053d3322ac", "4.0.0.0", false);
				Add(d, "Microsoft.WindowsCE.Forms", "969db8053d3322ac", "1.0.5000.0", null, null, "969db8053d3322ac", "4.0.0.0", false);
				Add(d, "Microsoft.WindowsCE.Forms", "969db8053d3322ac", "1.0.5500.0", null, null, "969db8053d3322ac", "4.0.0.0", false);
				Add(d, "System.Data.SqlClient", "969db8053d3322ac", "1.0.5000.0", null, "System.Data", "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Data.SqlClient", "969db8053d3322ac", "1.0.5500.0", null, "System.Data", "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Data.Common", "969db8053d3322ac", "1.0.5000.0", null, "System.Data", "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Data.Common", "969db8053d3322ac", "1.0.5500.0", null, "System.Data", "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Windows.Forms.DataGrid", "969db8053d3322ac", "1.0.5000.0", null, "System.Windows.Forms", "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Windows.Forms.DataGrid", "969db8053d3322ac", "1.0.5500.0", null, "System.Windows.Forms", "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System", "969db8053d3322ac", "2.0.0.0", "2.0.10.0", null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Xml", "969db8053d3322ac", "2.0.0.0", "2.0.10.0", null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Drawing", "969db8053d3322ac", "2.0.0.0", "2.0.10.0", null, "b03f5f7f11d50a3a", "4.0.0.0", false);
				Add(d, "System.Web.Services", "969db8053d3322ac", "2.0.0.0", "2.0.10.0", null, "b03f5f7f11d50a3a", "4.0.0.0", false);
				Add(d, "System.Windows.Forms", "969db8053d3322ac", "2.0.0.0", "2.0.10.0", null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Data", "969db8053d3322ac", "2.0.0.0", "2.0.10.0", null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Messaging", "969db8053d3322ac", "2.0.0.0", "2.0.10.0", null, "b03f5f7f11d50a3a", "4.0.0.0", false);
				Add(d, "System.Data.SqlClient", "969db8053d3322ac", "2.0.0.0", "2.0.10.0", "System.Data", "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Data.Common", "969db8053d3322ac", "2.0.0.0", "2.0.10.0", "System.Data", "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Windows.Forms.DataGrid", "969db8053d3322ac", "2.0.0.0", "2.0.10.0", "System.Windows.Forms", "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "Microsoft.VisualBasic", "969db8053d3322ac", "8.0.0.0", "8.0.10.0", null, "b03f5f7f11d50a3a", "10.0.0.0", false);
				Add(d, "System", "969db8053d3322ac", "3.5.0.0", "3.9.0.0", null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Xml", "969db8053d3322ac", "3.5.0.0", "3.9.0.0", null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Drawing", "969db8053d3322ac", "3.5.0.0", "3.9.0.0", null, "b03f5f7f11d50a3a", "4.0.0.0", false);
				Add(d, "System.Web.Services", "969db8053d3322ac", "3.5.0.0", "3.9.0.0", null, "b03f5f7f11d50a3a", "4.0.0.0", false);
				Add(d, "System.Windows.Forms", "969db8053d3322ac", "3.5.0.0", "3.9.0.0", null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Data", "969db8053d3322ac", "3.5.0.0", "3.9.0.0", null, "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Messaging", "969db8053d3322ac", "3.5.0.0", "3.9.0.0", null, "b03f5f7f11d50a3a", "4.0.0.0", false);
				Add(d, "System.Data.SqlClient", "969db8053d3322ac", "3.5.0.0", "3.9.0.0", "System.Data", "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Windows.Forms.DataGrid", "969db8053d3322ac", "3.5.0.0", "3.9.0.0", "System.Windows.Forms", "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "Microsoft.VisualBasic", "969db8053d3322ac", "8.1.0.0", "8.1.5.0", "Microsoft.VisualBasic", "b03f5f7f11d50a3a", "10.0.0.0", false);
				Add(d, "System.Data.SqlClient", "3be235df1c8d2ad3", "3.5.0.0", null, "System.Data", "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Data.SqlServerCe", "3be235df1c8d2ad3", "3.5.0.0", null, null, "89845dcd8080cc91", "3.5.0.0", false);
				Add(d, "System.Data.SqlServerCe", "3be235df1c8d2ad3", "3.5.1.0", "3.5.200.999", null, "89845dcd8080cc91", "3.5.0.0", false);
				Add(d, "System.Data.SqlClient", "3be235df1c8d2ad3", "3.0.3600.0", null, "System.Data", "b77a5c561934e089", "4.0.0.0", false);
				Add(d, "System.Data.SqlServerCe", "3be235df1c8d2ad3", "3.0.3600.0", null, null, "89845dcd8080cc91", "9.0.242.0", false);
				Add(d, "system.xml.linq", "969db8053d3322ac", "3.5.0.0", "3.9.0.0", null, "b77a5c561934e089", "3.5.0.0", false);
				Add(d, "system.data.DataSetExtensions", "969db8053d3322ac", "3.5.0.0", "3.9.0.0", null, "b77a5c561934e089", "3.5.0.0", false);
				Add(d, "System.Core", "969db8053d3322ac", "3.5.0.0", "3.9.0.0", null, "b77a5c561934e089", "3.5.0.0", false);
				Add(d, "System.ServiceModel", "969db8053d3322ac", "3.5.0.0", "3.9.0.0", null, "b77a5c561934e089", "3.0.0.0", false);
				Add(d, "System.Runtime.Serialization", "969db8053d3322ac", "3.5.0.0", "3.9.0.0", null, "b77a5c561934e089", "3.0.0.0", false);
				Add(d, "mscorlib", "7cec85d7bea7798e", "2.0.5.0", "99.0.0.0", null, "b77a5c561934e089", "4.0.0.0", true);
				Add(d, "System", "7cec85d7bea7798e", "2.0.5.0", "99.0.0.0", null, "b77a5c561934e089", "4.0.0.0", true);
				Add(d, "System.ComponentModel.Composition", "31bf3856ad364e35", "2.0.5.0", "99.0.0.0", null, "b77a5c561934e089", "4.0.0.0", true);
				Add(d, "System.ComponentModel.DataAnnotations", "ddd0da4d3e678217", "2.0.5.0", "99.0.0.0", null, "31bf3856ad364e35", "4.0.0.0", true);
				Add(d, "System.Core", "7cec85d7bea7798e", "2.0.5.0", "99.0.0.0", null, "b77a5c561934e089", "4.0.0.0", true);
				Add(d, "System.Net", "7cec85d7bea7798e", "2.0.5.0", "99.0.0.0", null, "b03f5f7f11d50a3a", "4.0.0.0", true);
				Add(d, "System.Numerics", "31bf3856ad364e35", "2.0.5.0", "99.0.0.0", null, "b77a5c561934e089", "4.0.0.0", true);
				Add(d, "Microsoft.CSharp", "31bf3856ad364e35", "2.0.5.0", "99.0.0.0", null, "b03f5f7f11d50a3a", "4.0.0.0", true);
				Add(d, "System.Runtime.Serialization", "7cec85d7bea7798e", "2.0.5.0", "99.0.0.0", null, "b77a5c561934e089", "4.0.0.0", true);
				Add(d, "System.ServiceModel", "31bf3856ad364e35", "2.0.5.0", "99.0.0.0", null, "b77a5c561934e089", "4.0.0.0", true);
				Add(d, "System.ServiceModel.Web", "7cec85d7bea7798e", "2.0.5.0", "99.0.0.0", null, "31bf3856ad364e35", "4.0.0.0", true);
				Add(d, "System.Xml", "7cec85d7bea7798e", "2.0.5.0", "99.0.0.0", null, "b77a5c561934e089", "4.0.0.0", true);
				Add(d, "System.Xml.Linq", "31bf3856ad364e35", "2.0.5.0", "99.0.0.0", null, "b77a5c561934e089", "4.0.0.0", true);
				Add(d, "System.Xml.Serialization", "31bf3856ad364e35", "2.0.5.0", "99.0.0.0", null, "b77a5c561934e089", "4.0.0.0", true);
				Add(d, "System.Windows", "7cec85d7bea7798e", "2.0.5.0", "99.0.0.0", null, "b03f5f7f11d50a3a", "4.0.0.0", true);
				return d;
			}
		}

		static string GetKey(string name, string publicKeyToken) => name + ", " + publicKeyToken;

		static readonly byte[] ecmaTokenData = new byte[] { 0xB7, 0x7A, 0x5C, 0x56, 0x19, 0x34, 0xE0, 0x89 };
		static readonly byte[] silverlightPlatformTokenData = new byte[] { 0x7C, 0xEC, 0x85, 0xD7, 0xBE, 0xA7, 0x79, 0x8E };
		static readonly byte[] silverlightTokenData = new byte[] { 0x31, 0xBF, 0x38, 0x56, 0xAD, 0x36, 0x4E, 0x35 };

		/// <summary>
		/// <c>true</c> if the reference could be redirected: it has the Retargetable flag, or it has a name that's
		/// redirected without it. It's called for every reference that's resolved (also one that's in the resolver's
		/// cache), so it's a fast check: almost all references to <c>mscorlib</c>, <c>System</c> and
		/// <c>System.Core</c> are references to the assemblies of .NET Framework (the ECMA public key token), and they
		/// aren't redirected.
		/// </summary>
		public static bool IsCandidate(IAssembly assembly) {
			if ((assembly.Attributes & AssemblyAttributes.Retargetable) != 0)
				return true;
			var name = assembly.Name;
			if (UTF8String.IsNullOrEmpty(name))
				return false;
			// All names start with "System", "Microsoft." or "mscorlib"
			char first = name.String[0];
			if (first != 'S' && first != 's' && first != 'M' && first != 'm')
				return false;
			// A public key isn't checked here (its token must be calculated): Apply() checks it
			var tokenData = (assembly.PublicKeyOrToken as PublicKeyToken)?.Data;
			if (tokenData is not null && Utils.Equals(tokenData, ecmaTokenData) && UTF8String.IsNullOrEmpty(assembly.Culture))
				return false;
			if (IsCorLib(name.String))
				return true;
			if (GetPortabilityIndex(name.String) < 0)
				return false;
			return tokenData is null ? assembly.PublicKeyOrToken is PublicKey :
				Utils.Equals(tokenData, silverlightPlatformTokenData) || Utils.Equals(tokenData, silverlightTokenData);
		}

		/// <summary>
		/// <c>true</c> if the references of the module can be redirected: it's a module that the CLR of .NET Framework
		/// loads. A module of another framework (Silverlight, Windows Phone, Xamarin, .NET) is loaded by that
		/// framework's runtime: its references are references to the assemblies of its own framework (eg. the files
		/// next to it) and aren't redirected.
		/// <br/>
		/// The <c>TargetFrameworkAttribute</c> of the module's assembly decides (.NET Framework, or a portable or
		/// .NET Standard library that .NET Framework can load). Without it, the module's core library decides: other
		/// frameworks have their own <c>mscorlib</c> (2.0.5.0, public key token 7cec85d7bea7798e, no Retargetable
		/// flag; a portable library's reference to it has the flag).
		/// </summary>
		public static bool IsModuleOfNetFramework(ModuleDef module) {
			if (TargetRuntimeDetector.TryGetTargetFrameworkName(module, out var framework)) {
				return StringComparer.OrdinalIgnoreCase.Equals(framework, ".NETFramework") ||
					StringComparer.OrdinalIgnoreCase.Equals(framework, ".NETPortable") ||
					StringComparer.OrdinalIgnoreCase.Equals(framework, ".NETStandard");
			}
			var corLib = module.CorLibTypes.AssemblyRef;
			if (corLib is null || UTF8String.IsNullOrEmpty(corLib.Name))
				return true;
			// System.Runtime, System.Private.CoreLib, netstandard
			if (!IsCorLib(corLib.Name.String))
				return TargetRuntimeDetector.Detect(module) != TargetRuntime.DotNet;
			if (corLib.IsRetargetable)
				return true;
			var tokenData = PublicKeyBase.ToPublicKeyToken(corLib.PublicKeyOrToken)?.Data;
			return tokenData is null || tokenData.Length == 0 || Utils.Equals(tokenData, ecmaTokenData);
		}

		static bool IsCorLib(string name) => name.Equals("mscorlib", StringComparison.OrdinalIgnoreCase);

		/// <summary>
		/// The CLR loads its own <c>mscorlib</c> for every reference with that name, with any version and public key
		/// token (eg. a Silverlight library's <c>mscorlib</c> 2.0.5.0 without the Retargetable flag)
		/// </summary>
		/// <param name="assembly">The reference</param>
		/// <param name="corLibVersion">The version of the CLR's <c>mscorlib</c></param>
		/// <returns>The new reference, or <paramref name="assembly"/> if it's not a reference to <c>mscorlib</c></returns>
		public static IAssembly ApplyCorLib(IAssembly assembly, Version corLibVersion) {
			if (UTF8String.IsNullOrEmpty(assembly.Name) || !IsCorLib(assembly.Name.String) || assembly.IsContentTypeWindowsRuntime)
				return assembly;
			if (Utils.CompareTo(assembly.Version, corLibVersion) == 0 && (assembly.Attributes & AssemblyAttributes.Retargetable) == 0 && UTF8String.IsNullOrEmpty(assembly.Culture) &&
				PublicKeyBase.TokenEquals(PublicKeyBase.ToPublicKeyToken(assembly.PublicKeyOrToken), ecmaToken))
				return assembly;
			var result = Create(assembly, null, ecmaToken, corLibVersion);
			// Also a reference with a culture
			result.Culture = UTF8String.Empty;
			return result;
		}

		static readonly string[] portabilityNames = new[] { "System", "System.Core", "Microsoft.VisualBasic", "System.ComponentModel.Composition" };

		static int GetPortabilityIndex(string name) {
			for (int i = 0; i < portabilityNames.Length; i++) {
				if (portabilityNames[i].Equals(name, StringComparison.OrdinalIgnoreCase))
					return i;
			}
			return -1;
		}

		/// <summary>
		/// Gets the assembly that the CLR loads for the reference
		/// </summary>
		/// <param name="assembly">The reference</param>
		/// <param name="isClr40">The CLR is 4.0 or later: references of portable libraries are redirected too</param>
		/// <param name="supportsPlatformPortability"><c>false</c> if the application's config file turns the
		/// redirect of Silverlight platform assemblies (public key token 7cec85d7bea7798e) without the Retargetable
		/// flag off</param>
		/// <param name="supportsLibraryPortability"><c>false</c> if the application's config file turns the redirect
		/// of Silverlight library assemblies (public key token 31bf3856ad364e35) without the Retargetable flag off</param>
		/// <returns>The new reference, or <paramref name="assembly"/> if it's not redirected</returns>
		public static IAssembly Apply(IAssembly assembly, bool isClr40, bool supportsPlatformPortability, bool supportsLibraryPortability) {
			// Only an assembly with a strong name and without a culture is redirected
			if (!UTF8String.IsNullOrEmpty(assembly.Culture) && !assembly.Culture.String.Equals("neutral", StringComparison.OrdinalIgnoreCase))
				return assembly;
			if (assembly.IsContentTypeWindowsRuntime || UTF8String.IsNullOrEmpty(assembly.Name))
				return assembly;
			var token = PublicKeyBase.ToPublicKeyToken(assembly.PublicKeyOrToken);
			if (PublicKeyBase.IsNullOrEmpty2(token))
				return assembly;
			var version = Utils.CreateVersionWithNoUndefinedValues(assembly.Version);
			var tokenData = token.Data;

			if ((assembly.Attributes & AssemblyAttributes.Retargetable) != 0) {
				if (!Table.Entries.TryGetValue(GetKey(assembly.Name.String, token.ToString()), out var list))
					return assembly;
				foreach (var entry in list) {
					if (entry.IsPortable && !isClr40)
						continue;
					bool isVersion = entry.Highest is null ? Utils.CompareTo(version, entry.Lowest) == 0 :
						Utils.CompareTo(version, entry.Lowest) >= 0 && Utils.CompareTo(version, entry.Highest) <= 0;
					if (isVersion)
						return Create(assembly, entry.NewName, entry.NewPublicKeyToken, entry.NewVersion);
				}
				return assembly;
			}

			// Portability
			if (!isClr40)
				return assembly;
			int index = GetPortabilityIndex(assembly.Name.String);
			if (index < 0 || Utils.CompareTo(version, portabilityLowest) < 0 || Utils.CompareTo(version, portabilityHighest) > 0)
				return assembly;
			if (index <= 1) {
				// System, System.Core
				if (supportsPlatformPortability && Utils.Equals(tokenData, silverlightPlatformTokenData))
					return Create(assembly, null, ecmaToken, version4);
			}
			else if (supportsLibraryPortability && Utils.Equals(tokenData, silverlightTokenData)) {
				// Microsoft.VisualBasic, System.ComponentModel.Composition
				return index == 2 ? Create(assembly, null, microsoftToken, version10) : Create(assembly, null, ecmaToken, version4);
			}
			return assembly;
		}
		static readonly Version portabilityLowest = new Version(2, 0, 0, 0);
		static readonly Version portabilityHighest = new Version(5, 9, 0, 0);
		static readonly Version version4 = new Version(4, 0, 0, 0);
		static readonly Version version10 = new Version(10, 0, 0, 0);
		static readonly PublicKeyToken ecmaToken = new PublicKeyToken(EcmaToken);
		static readonly PublicKeyToken microsoftToken = new PublicKeyToken(MicrosoftToken);

		static AssemblyNameInfo Create(IAssembly assembly, string? newName, PublicKeyToken newPublicKeyToken, Version newVersion) {
			var result = new AssemblyNameInfo(assembly) { PublicKeyOrToken = newPublicKeyToken, Version = newVersion };
			if (newName is not null)
				result.Name = newName;
			// It's a token now, and it's a reference to an assembly of .NET Framework (they don't have the flag)
			result.Attributes &= ~(AssemblyAttributes.PublicKey | AssemblyAttributes.Retargetable);
			return result;
		}
	}
}
