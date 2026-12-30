// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.DotNetHost;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Resolving {
	/// <summary>
	/// The parts of the .NET host that <see cref="DotNetAssemblyResolver"/> copies: its JSON reader (with comments,
	/// anything after the root is ignored), its version types and the roll forward rules
	/// (src/native/corehost in dotnet/runtime)
	/// </summary>
	public class DotNetHostParsingTests {
		static JsonValue? Parse(string json) => JsonReader.TryParse(Encoding.UTF8.GetBytes(json));

		[Fact]
		public void JsonObjectsArraysAndValuesAreRead() {
			var json = Parse("{\"a\": [1, -2.5e+3, true, false, null, \"s\"], \"b\": {\"c\": \"d\"}}");
			Assert.NotNull(json);
			var a = json["a"]!;
			// Strings: Mono's xUnit compares a byte enum array with another enum sequence as different
			Assert.Equal(new[] { "Number", "Number", "True", "False", "Null", "String" }, a.Elements.Select(e => e.Kind.ToString()).ToArray());
			Assert.Equal("-2.5e+3", a.Elements[1].NumberText);
			Assert.Equal("d", json["b"]!.GetString("c"));
			Assert.Null(json["x"]);
		}

		// Like the host: comments, a UTF-8 BOM, and anything after the root value
		[Theory]
		[InlineData("// comment\n{/* c */\"a\" /**/ : // x\n \"b\"}")]
		[InlineData("\uFEFF{\"a\": \"b\"}")]
		[InlineData("{\"a\": \"b\"} trailing garbage {")]
		public void JsonLikeTheHostIsRead(string text) => Assert.Equal("b", Parse(text)?.GetString("a"));

		// Fixed in this commit: after the host has skipped a UTF-8 BOM, RapidJSON skips the bytes EF, BB and BF if
		// they're there (each one), so the host also reads a file with a second or a partial BOM
		[Theory]
		[InlineData(new byte[] { 0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF })]
		[InlineData(new byte[] { 0xEF, 0xBB })]
		[InlineData(new byte[] { 0xEF, 0xBF })]
		[InlineData(new byte[] { 0xBB })]
		[InlineData(new byte[] { 0xBF })]
		[InlineData(new byte[] { 0xEF, 0xBB, 0xBF, 0xBB, 0xBF })]
		public void JsonWithBomBytesLikeTheHostIsRead(byte[] prefix) {
			var data = prefix.Concat(Encoding.UTF8.GetBytes("{\"a\": \"b\"}")).ToArray();
			Assert.Equal("b", JsonReader.TryParse(data)?.GetString("a"));
		}

		// RapidJSON skips each byte only once and only in this order
		[Theory]
		[InlineData(new byte[] { 0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF, 0xEF })]
		[InlineData(new byte[] { 0xBB, 0xEF })]
		[InlineData(new byte[] { 0xBF, 0xBF })]
		public void JsonWithOtherBomBytesIsNotRead(byte[] prefix) {
			var data = prefix.Concat(Encoding.UTF8.GetBytes("{\"a\": \"b\"}")).ToArray();
			Assert.Null(JsonReader.TryParse(data));
		}

		[Theory]
		[InlineData("")]
		[InlineData("[1]")]
		[InlineData("\"s\"")]
		[InlineData("{\"a\": }")]
		[InlineData("{\"a\": 1,}")]
		[InlineData("{\"a\": [1,]}")]
		[InlineData("{\"a\": 01}")]
		[InlineData("{\"a\": 1.}")]
		[InlineData("{\"a\": \"\\x\"}")]
		[InlineData("{\"a\": \"\\uD800\"}")]
		[InlineData("{\"a\": \"\\uDC00\"}")]
		[InlineData("{\"a\": \"line\nbreak\"}")]
		[InlineData("{\"a\": tru}")]
		[InlineData("{\"a\": \"b\" /* unterminated")]
		[InlineData("{\"a\": \"b\"")]
		[InlineData("{'a': 1}")]
		[InlineData("/")]
		[InlineData("/x {}")]
		[InlineData("{\"a\": tr")]
		[InlineData("{/x}")]
		[InlineData("{\"a")]
		[InlineData("{\"a\" /x: 1}")]
		[InlineData("{\"a\" 1}")]
		[InlineData("{\"a\": /x 1}")]
		[InlineData("{\"a\": 1 /x}")]
		[InlineData("{\"a\": 1, /x}")]
		[InlineData("{\"a\": [/x]}")]
		[InlineData("{\"a\": [1 /x]}")]
		[InlineData("{\"a\": [1")]
		[InlineData("{\"a\": [1, /x]}")]
		[InlineData("{\"a\": [1}")]
		[InlineData("{\"a\": -")]
		[InlineData("{\"a\": 1e}")]
		[InlineData("{\"a\": 1.8e308}")]
		[InlineData("{\"a\": \"\\n\u0001\"}")]
		[InlineData("{\"a\": \"\\")]
		[InlineData("{\"a\": \"\\u12\"}")]
		[InlineData("{\"a\": \"\\u12")]
		[InlineData("{\"a\": \"\\n abc")]
		public void InvalidJsonIsNull(string text) => Assert.Null(Parse(text));

		// Like the host: a number must fit in a double. A NUL byte isn't valid outside a comment. (Two BOMs are valid,
		// see JsonWithBomBytesLikeTheHostIsRead.)
		[Theory]
		[InlineData("{\"a\": 1e309}")]
		[InlineData("{\"a\": -1e309}")]
		[InlineData("{\"a\": 1\u0000}")]
		public void InvalidJsonLikeTheHostIsNull(string text) => Assert.Null(Parse(text));

		// A NUL byte in a comment is part of the comment (the host stops at it: the data ends there)
		[Theory]
		[InlineData("/* a\u0000b */{\"a\": 1}")]
		[InlineData("// a\u0000\n{\"a\": 1}")]
		public void ANulByteInACommentIsPartOfTheComment(string text) => Assert.Equal("1", Parse(text)!["a"]!.NumberText);

		[Theory]
		[InlineData("{\"a\": 1e308}")]
		[InlineData("{\"a\": 1e-400}")]
		[InlineData("{\"a\": 123456789012345678901234567890}")]
		[InlineData("{\"a\": 1}\u0000 after the root")]
		public void NumbersAndDataAfterTheRootLikeTheHost(string text) => Assert.NotNull(Parse(text));

		[Fact]
		public void AStringEndsAtANulCharButANameDoesNot() {
			var json = Parse("{\"a\\u0000b\": \"x\\u0000y\"}")!;
			Assert.Equal("x", json.Members[0].Value.String);
			Assert.Null(json["a"]);
			Assert.Equal("a", JsonValue.CString(json.Members[0].Key));
		}

		// Like the host: the integer digits are a double that can't be infinite, and a positive exponent can't be
		// larger than 308 + the fraction digits
		[Fact]
		public void NumbersTooBigForTheHostAreInvalid() {
			Assert.Null(Parse("{\"a\": 1" + new string('0', 400) + "e-300}"));
			Assert.Null(Parse("{\"a\": 0e400}"));
			Assert.Null(Parse("{\"a\": 1e99999999999999999999}"));
			Assert.NotNull(Parse("{\"a\": 1" + new string('0', 300) + "e-300}"));
			Assert.NotNull(Parse("{\"a\": 0.05e309}"));
			Assert.NotNull(Parse("{\"a\": 1e-99999999999999999999}"));
		}

		// The host adds a library's assets for each copy of its name in "libraries", dnlib only once
		[Fact]
		public void ARepeatedLibraryNameAddsItsAssetsOnce() {
			var json = JsonReader.TryParse(System.Text.Encoding.UTF8.GetBytes(@"{""runtimeTarget"": ""t"", ""targets"": {""t"": {""L/1"": {""runtime"": {""a.dll"": {}, ""b.dll"": {}}}}},
				""libraries"": {""L/1"": {""type"": ""package""}, ""L/1"": {""type"": ""project""}, ""L/1"": {""type"": ""package""}}}"));
			var deps = DepsJson.Read("unused.deps.json", json, true, new[] { "any" }, null, null);
			Assert.True(deps.IsValid);
			var entries = deps.GetEntries(DepsAssetType.Runtime);
			Assert.Equal(new[] { "a", "b" }, entries.Select(a => a.Asset.Name));
			Assert.All(entries, a => Assert.Equal("package", a.LibraryType));
		}

		// null, true and false where an object is needed are invalid (the host doesn't check the type and reads
		// them as empty objects). A missing member is an empty object.
		[Theory]
		[InlineData("{}", true)]
		[InlineData("{\"runtime\": {}}", true)]
		[InlineData("{\"runtime\": {\"a.dll\": {}}}", true)]
		[InlineData("{\"runtimeTargets\": {}}", true)]
		[InlineData("null", false)]
		[InlineData("true", false)]
		[InlineData("{\"runtime\": null}", false)]
		[InlineData("{\"runtime\": false}", false)]
		[InlineData("{\"runtime\": {\"a.dll\": null}}", false)]
		[InlineData("{\"runtime\": {\"a.dll\": true}}", false)]
		[InlineData("{\"runtimeTargets\": null}", false)]
		public void DepsJsonObjectsMustBeObjects(string library, bool valid) {
			var text = "{\"runtimeTarget\": \"t\", \"targets\": {\"t\": {\"L/1\": " + library + "}}, \"libraries\": {\"L/1\": {\"type\": \"package\"}}}";
			var deps = DepsJson.Read("unused.deps.json", JsonReader.TryParse(System.Text.Encoding.UTF8.GetBytes(text)), true, new[] { "any" }, null, null);
			Assert.Equal(valid, deps.IsValid);
		}

		[Theory]
		[InlineData("{\"runtimeTarget\": \"t\"}", true)]
		[InlineData("{\"runtimeTarget\": \"t\", \"targets\": {\"t\": {}}, \"libraries\": {}}", true)]
		[InlineData("{\"runtimeTarget\": \"t\", \"targets\": {\"t\": null}}", false)]
		[InlineData("{\"runtimeTarget\": \"t\", \"libraries\": true}", false)]
		public void DepsJsonTargetsAndLibrariesMustBeObjects(string text, bool valid) {
			var deps = DepsJson.Read("unused.deps.json", JsonReader.TryParse(System.Text.Encoding.UTF8.GetBytes(text)), true, new[] { "any" }, null, null);
			Assert.Equal(valid, deps.IsValid);
		}

		// A repeated asset name (eg. a hostile file with a million copies of a missing asset, each one was looked up in each
		// probe directory) is used once
		[Fact]
		public void ARepeatedAssetNameIsUsedOnce() {
			var json = JsonReader.TryParse(System.Text.Encoding.UTF8.GetBytes(@"{""runtimeTarget"": ""t"", ""targets"": {""t"": {
				""L/1"": {""runtime"": {""a.dll"": {}, ""b.dll"": {}, ""a.dll"": {}, ""b.dll"": {""assemblyVersion"": ""2.0.0.0""}}},
				""R/1"": {""runtimeTargets"": {""r/x/c.dll"": {""rid"": ""any"", ""assetType"": ""runtime""}, ""r/x/c.dll"": {""rid"": ""any"", ""assetType"": ""runtime""}, ""r/y/c.dll"": {""rid"": ""any"", ""assetType"": ""runtime""}}}}},
				""libraries"": {""L/1"": {""type"": ""package""}, ""R/1"": {""type"": ""package""}}}"));
			var deps = DepsJson.Read("unused.deps.json", json, true, new[] { "any" }, null, null);
			Assert.True(deps.IsValid);
			Assert.Equal(new[] { "a.dll", "b.dll", "r/x/c.dll", "r/y/c.dll" }, deps.GetEntries(DepsAssetType.Runtime).Select(a => a.Asset.RelativePath.Replace('\\', '/')).OrderBy(a => a, StringComparer.Ordinal));
		}

		// Existing directories are listed once, a missing file or directory is answered by its parent's listing
		[Fact]
		public void TheFileExistenceCacheFindsTheFilesThatExist() {
			using var temp = new TempDirectory();
			var dir = temp.Path;
			Directory.CreateDirectory(Path.Combine(dir, "a", "b"));
			File.WriteAllText(Path.Combine(dir, "a", "b", "x.dll"), "");
			var cache = new FileExistenceCache();
			cache.AddRoot(dir);
			var sep = Path.DirectorySeparatorChar;
			Assert.True(cache.FileExists(Path.Combine(dir, "a", "b", "x.dll")));
			// dnlib (and Windows): ".." is removed from the text, a missing "c" doesn't matter. The kernel on Linux and
			// macOS needs "c" (see FileExistenceCache), real deps.json files have no "..".
			Assert.True(cache.FileExists(dir + sep + "a" + sep + sep + "c" + sep + ".." + sep + "b" + sep + "x.dll"));
			Assert.False(cache.FileExists(Path.Combine(dir, "a", "b", "y.dll")));
			Assert.False(cache.FileExists(Path.Combine(dir, "a", "b")));
			Assert.False(cache.FileExists(Path.Combine(dir, "missing", "b", "x.dll")));
			Assert.False(cache.FileExists(Path.Combine(dir, "a", "b", "x.dll", "z.dll")));
			Assert.False(cache.FileExists(dir + sep + "a\u0000b"));
			// Outside a root: its parent directories are listed
			Assert.True(new FileExistenceCache().FileExists(Path.Combine(dir, "a", "b", "x.dll")));
		}

		[Fact]
		public void DirectoryNamesInTheFileExistenceCacheCanDifferOnlyInCase() {
			using var temp = new TempDirectory();
			Assert.SkipUnless(CaseSensitiveDirectory.TryEnable(temp.Path), "The file system isn't case sensitive");
			string lower = temp.GetPath("dir"), upper = temp.GetPath("DIR");
			Directory.CreateDirectory(lower);
			Directory.CreateDirectory(upper);
			File.WriteAllText(Path.Combine(lower, "lower.dll"), "");
			File.WriteAllText(Path.Combine(upper, "upper.dll"), "");
			string[][] allRoots = [[lower, upper], [lower], [temp.Path], []];
			foreach (var roots in allRoots) {
				var cache = new FileExistenceCache();
				foreach (var root in roots)
					cache.AddRoot(root);
				Assert.True(cache.FileExists(Path.Combine(lower, "lower.dll")));
				Assert.True(cache.FileExists(Path.Combine(upper, "upper.dll")));
				Assert.False(cache.FileExists(Path.Combine(lower, "upper.dll")));
				Assert.False(cache.FileExists(Path.Combine(upper, "lower.dll")));
			}
		}

		// A path is checked from the top down: a deeply nested missing path costs one lookup, nothing is cached
		[Fact]
		public void TheFileExistenceCacheChecksDeepPathsFromTheTop() {
			using var temp = new TempDirectory();
			var dir = temp.Path;
			// 20 levels: .NET Framework can't create a path longer than 260 chars (a long missing path is fine)
			var deep = Path.Combine(dir, Path.Combine([.. Enumerable.Range(0, 20).Select(i => "d" + i)]));
			Directory.CreateDirectory(deep);
			File.WriteAllText(Path.Combine(deep, "x.dll"), "");
			File.WriteAllText(Path.Combine(dir, "file.dll"), "");
			var cache = new FileExistenceCache();
			cache.AddRoot(dir);
			Assert.True(cache.FileExists(Path.Combine(deep, "x.dll")));
			Assert.False(cache.FileExists(Path.Combine(deep, "y.dll")));
			var missing = Path.Combine(dir, Path.Combine([.. Enumerable.Range(0, 100).Select(i => "m" + i)]));
			for (int i = 0; i < 1000; i++)
				Assert.False(cache.FileExists(Path.Combine(missing, "x" + i + ".dll")));
			// A file isn't a directory
			for (int i = 0; i < 100; i++)
				Assert.False(cache.FileExists(Path.Combine(dir, "file.dll", "x" + i + ".dll")));
			Assert.False(cache.FileExists(dir));
		}

		// A path with many missing directories under a deep directory chain: the walk starts at the deepest directory
		// that's already listed, not at the root (a deep chain took seconds)
		[Fact]
		public void TheFileExistenceCacheStartsAtTheDeepestListedDirectory() {
			using var temp = new TempDirectory();
			var deep = Path.Combine(temp.Path, Path.Combine([.. Enumerable.Range(0, 20).Select(i => "d" + i)]));
			Directory.CreateDirectory(deep);
			var cache = new FileExistenceCache();
			cache.AddRoot(temp.Path);
			var missing = Path.Combine(deep, Path.Combine([.. Enumerable.Range(0, 12).Select(i => "m" + i)]));
			Assert.False(cache.FileExists(Path.Combine(missing, "x.dll")));
			Assert.Equal(21, cache.WalkSteps);
			for (int i = 0; i < 10; i++)
				Assert.False(cache.FileExists(Path.Combine(missing, "y" + i + ".dll")));
			Assert.Equal(21 + 10, cache.WalkSteps);
		}

		// The listings are keyed by the path's text: a directory reached through many paths (eg. links to ".") is listed
		// for each one. The cached names have a limit, then File.Exists() answers.
		[Fact]
		public void TheFileExistenceCacheHasASizeLimit() {
			using var temp = new TempDirectory();
			var dir = Path.Combine(temp.Path, "d");
			Directory.CreateDirectory(dir);
			for (int i = 0; i < 100; i++)
				File.WriteAllText(Path.Combine(dir, "file" + i + ".dll"), "");
			Assert.SkipUnless(Fifo.TryCreateSymbolicLink(Path.Combine(temp.Path, "l0"), "."), "ln is needed");
			for (int i = 1; i < 50; i++)
				Assert.True(Fifo.TryCreateSymbolicLink(Path.Combine(temp.Path, "l" + i), "."));
			foreach (var max in new long[] { 16 * 1024 * 1024, 10000 }) {
				var cache = new FileExistenceCache { MaxCachedChars = max };
				cache.AddRoot(temp.Path);
				// Each link is another path of the same directories
				for (int i = 0; i < 50; i++) {
					var alias = Path.Combine(temp.Path, "l" + i, "d");
					Assert.True(cache.FileExists(Path.Combine(alias, "file" + i + ".dll")));
					Assert.True(cache.FileExists(Path.Combine(alias, "file" + (i + 50) + ".dll")));
					Assert.False(cache.FileExists(Path.Combine(alias, "missing.dll")));
				}
				if (max == 10000)
					Assert.InRange(cache.CachedChars, 1, max + 3000);
				else
					Assert.True(cache.CachedChars > 50 * 100 * 10);
			}
		}

		// A small limit of the cached names: the directories aren't listed, File.Exists() answers. A root that's added
		// again is used once.
		[Fact]
		public void TheFileExistenceCacheUsesFileExistsAfterItsSizeLimit() {
			using var temp = new TempDirectory();
			Directory.CreateDirectory(Path.Combine(temp.Path, "a", "b"));
			File.WriteAllText(Path.Combine(temp.Path, "a", "b", "x.dll"), "");
			File.WriteAllText(Path.Combine(temp.Path, "y.dll"), "");
			var cache = new FileExistenceCache { MaxCachedChars = 1 };
			cache.AddRoot(temp.Path);
			cache.AddRoot(temp.Path + Path.DirectorySeparatorChar);
			cache.AddRoot(Path.Combine(temp.Path, "a"));
			Assert.True(cache.FileExists(Path.Combine(temp.Path, "y.dll")));
			Assert.False(cache.FileExists(Path.Combine(temp.Path, "z.dll")));
			Assert.True(cache.FileExists(Path.Combine(temp.Path, "a", "b", "x.dll")));
			Assert.False(cache.FileExists(Path.Combine(temp.Path, "a", "b", "z.dll")));
			// Only the first directory was listed (and not kept): its path and its names "a" and "y.dll"
			Assert.Equal(Path.GetFullPath(temp.Path).TrimEnd(Path.DirectorySeparatorChar).Length + 1 + 16 + 5 + 16, cache.CachedChars);
		}

		// A file is answered by File.Exists() if a directory of its path is a file (it can't be listed)
		[Fact]
		public void TheFileExistenceCacheDoesNotListAFile() {
			using var temp = new TempDirectory();
			File.WriteAllText(Path.Combine(temp.Path, "file.dll"), "");
			var cache = new FileExistenceCache();
			cache.AddRoot(temp.Path);
			Assert.False(cache.FileExists(Path.Combine(temp.Path, "file.dll", "x.dll")));
			Assert.False(cache.FileExists(Path.Combine(temp.Path, "file.dll", "d", "x.dll")));
			Assert.True(cache.FileExists(Path.Combine(temp.Path, "file.dll")));
		}

		// A drive root and an empty path aren't files
		[Fact]
		public void TheFileExistenceCacheSaysADriveRootIsNotAFile() {
			using var temp = new TempDirectory();
			var cache = new FileExistenceCache();
			Assert.False(cache.FileExists(Path.GetPathRoot(temp.Path)!));
			Assert.False(cache.FileExists(""));
		}

		// Only Linux and macOS have automount directories (/net/<host>/): a path in one that isn't in a root's is
		// another computer's path
		[Fact]
		public void TheFileExistenceCacheKnowsAutomountPaths() {
			using var temp = new TempDirectory();
			var cache = new FileExistenceCache();
			cache.AddRoot(temp.Path);
			bool isWindows = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows);
			Assert.Equal(!isWindows, cache.IsOtherAutomountPath("/net/host/x.dll"));
			// It's not looked up (it would mount the share)
			Assert.False(cache.FileExists("/net/host/x.dll"));
			Assert.False(cache.IsOtherAutomountPath(Path.Combine(temp.Path, "x.dll")));
		}

		// A root can be "/" or "C:\" ("C:" is the current directory of drive C)
		[Fact]
		public void TheFileExistenceCacheCanHaveADriveRootAsARoot() {
			using var temp = new TempDirectory();
			var deep = Path.Combine(temp.Path, Path.Combine([.. Enumerable.Range(0, 20).Select(i => "d" + i)]));
			Directory.CreateDirectory(deep);
			for (int i = 0; i < 10; i++)
				File.WriteAllText(Path.Combine(deep, "x" + i + ".dll"), "");
			var cache = new FileExistenceCache();
			cache.AddRoot(Path.GetPathRoot(temp.Path)!);
			// The first lookup lists the directories, the others use the parent's listing
			for (int i = 0; i < 10; i++) {
				Assert.True(cache.FileExists(Path.Combine(deep, "x" + i + ".dll")));
				Assert.False(cache.FileExists(Path.Combine(deep, "y" + i + ".dll")));
			}
		}

		[Fact]
		public void JsonEscapesAreDecoded() =>
			Assert.Equal("\"\\/\b\f\n\r\t\u00e9\U0001F600", Parse("{\"a\": \"\\\"\\\\\\/\\b\\f\\n\\r\\t\\u00e9\\uD83D\\uDE00\"}")?.GetString("a"));

		// A long string with escapes is decoded (the buffer for its UTF-8 bytes grows)
		[Fact]
		public void ALongJsonStringWithEscapesIsDecoded() {
			string x = new('x', 100), y = new('y', 200);
			Assert.Equal(x + "\n\u00e9" + y, Parse("{\"a\": \"" + x + "\\n\u00e9" + y + "\"}")?.GetString("a"));
		}

		[Fact]
		public void Utf8InJsonStringsIsDecoded() => Assert.Equal("Ünïcødé", Parse("{\"a\": \"Ünïcødé\"}")?.GetString("a"));

		// Like the host: the first member is used
		[Fact]
		public void TheFirstOfTwoMembersWithTheSameNameIsUsed() {
			var members = string.Join(",", Enumerable.Range(0, 20).Select(i => $"\"m{i}\": {i}"));
			var json = Parse("{\"a\": \"first\", " + members + ", \"a\": \"second\"}");
			Assert.Equal("first", json?.GetString("a"));
			Assert.Equal(21 + 1, json!.Members.Count);
		}

		[Fact]
		public void DeeplyNestedJsonIsNotRead() {
			Assert.NotNull(Parse("{\"a\":" + new string('[', JsonReader.MaxDepth - 1) + new string(']', JsonReader.MaxDepth - 1) + "}"));
			Assert.Null(Parse("{\"a\":" + new string('[', 100000) + new string(']', 100000) + "}"));
		}

		// Hostile files: too many values isn't a real file, repeated short values and empty objects/arrays are shared
		[Fact]
		public void TooManyValuesIsInvalidJson() {
			Assert.NotNull(Parse("{\"a\":[" + string.Join(",", Enumerable.Repeat("0", JsonReader.MaxValues - 2)) + "]}"));
			Assert.Null(Parse("{\"a\":[" + string.Join(",", Enumerable.Repeat("0", JsonReader.MaxValues - 1)) + "]}"));
		}

		[Fact]
		public void RepeatedValuesAreShared() {
			var longText = new string('x', JsonReader.MaxSharedLength + 1);
			var a = Parse($"{{\"a\": [1, 1, \"s\", \"s\", {{}}, {{}}, [], [], \"{longText}\", \"{longText}\"]}}")!["a"]!.Elements;
			Assert.Same(a[0], a[1]);
			Assert.Same(a[2], a[3]);
			Assert.Same(a[4], a[5]);
			Assert.Same(a[6], a[7]);
			Assert.NotSame(a[8], a[9]);
			Assert.Equal(longText, a[9].String);
			Assert.Empty(a[4].Members);
			Assert.Empty(a[6].Elements);
		}

		[Theory]
		[InlineData("8.0.0", true)]
		[InlineData("10.0.0-rc.1.25451.107", true)]
		[InlineData("1.2.3+build.5", true)]
		[InlineData("1.2.3-alpha+build", true)]
		[InlineData("1.2", false)]
		[InlineData("1.2.3.4", false)]
		[InlineData("01.2.3", false)]
		[InlineData("1.2.3-", false)]
		[InlineData("1.2.3-01", false)]
		[InlineData("1.2.3-a..b", false)]
		[InlineData("1.2.3-a_b", false)]
		[InlineData("v1.2.3", false)]
		[InlineData("1.2.3-a!b", false)]
		[InlineData("1.2.3+", false)]
		public void FrameworkVersionsAreSemanticVersions(string version, bool valid) {
			Assert.Equal(valid, FxVersion.TryParse(version, out var v));
			if (valid)
				Assert.Equal(version, v.ToString());
		}

		// A version number that doesn't fit in an int is an invalid version (the host's wraps or saturates,
		// depending on the OS)
		[Theory]
		[InlineData("2147483647.0.0", true)]
		[InlineData("2147483648.0.0", false)]
		[InlineData("0.4294967306.0", false)]
		[InlineData("0.0.99999999999999999999", false)]
		[InlineData("0.0.99999999999999999999-a", false)]
		public void AVersionNumberMustFitInAnInt(string version, bool valid) =>
			Assert.Equal(valid, FxVersion.TryParse(version, out _));

		// Numeric pre-release identifiers of any size are compared as numbers
		[Theory]
		[InlineData("1.0.0-4294967306", "1.0.0-11")]
		[InlineData("1.0.0-99999999999999999999", "1.0.0-99999999999999999998")]
		[InlineData("1.0.0-a.20", "1.0.0-a.9")]
		public void HugePreReleaseNumbersAreComparedAsNumbers(string higher, string lower) {
			Assert.True(FxVersion.TryParse(higher, out var h));
			Assert.True(FxVersion.TryParse(lower, out var l));
			Assert.True(h > l);
			Assert.True(l < h);
		}

		// Of two pre-release identifiers where one starts with the other, the longer one is higher
		[Fact]
		public void ALongerPreReleaseIdentifierIsHigher() {
			Assert.True(FxVersion.TryParse("1.0.0-alpha", out var a));
			Assert.True(FxVersion.TryParse("1.0.0-alphab", out var b));
			Assert.True(a < b);
			Assert.True(b > a);
		}

		// Deps.json versions are compared number by number
		[Theory]
		[InlineData("1.2.3.4", "2.0.0.0")]
		[InlineData("1.2.3.4", "1.3.0.0")]
		[InlineData("1.2.3.4", "1.2.4.0")]
		[InlineData("1.2.3.4", "1.2.3.5")]
		[InlineData("1.2", "1.2.0")]
		public void DepsJsonVersionsAreComparedNumberByNumber(string lower, string higher) {
			var l = DepsVersion.Parse(lower);
			var h = DepsVersion.Parse(higher);
			Assert.Equal(-1, l.CompareTo(h));
			Assert.Equal(1, h.CompareTo(l));
			Assert.Equal(0, h.CompareTo(DepsVersion.Parse(higher)));
		}

		// https://semver.org/#spec-item-11
		[Fact]
		public void FrameworkVersionsAreOrderedLikeSemVer() {
			var ordered = new[] { "1.0.0-alpha", "1.0.0-alpha.1", "1.0.0-alpha.beta", "1.0.0-beta", "1.0.0-beta.2", "1.0.0-beta.11", "1.0.0-rc.1", "1.0.0", "1.0.1", "1.1.0", "2.0.0", "10.0.0" };
			var versions = ordered.Select(s => { Assert.True(FxVersion.TryParse(s, out var v)); return v; }).ToArray();
			for (int i = 0; i < versions.Length; i++) {
				for (int j = 0; j < versions.Length; j++)
					Assert.Equal(i.CompareTo(j), System.Math.Sign(versions[i].CompareTo(versions[j])));
			}
			// Build metadata is ignored
			Assert.True(FxVersion.TryParse("1.0.0+a", out var a));
			Assert.True(FxVersion.TryParse("1.0.0+b", out var b));
			Assert.Equal(0, a.CompareTo(b));
		}

		[Theory]
		[InlineData("1.2", "1.2")]
		[InlineData("1.2.3.4", "1.2.3.4")]
		[InlineData("1.2.3", "1.2.3")]
		[InlineData("2147483647.0", "2147483647.0")]
		[InlineData("2147483648.0", "")]
		[InlineData("4294967295.0", "")]
		[InlineData("1", "")]
		[InlineData("1.2.3.4.5", "")]
		[InlineData("1.-2", "")]
		[InlineData("a.b", "")]
		[InlineData("4294967296.0", "")]
		[InlineData("1.2.", "")]
		[InlineData(".1.2", "")]
		[InlineData("1..2", "")]
		public void DepsJsonVersionsHave2To4Numbers(string version, string expected) => Assert.Equal(expected, DepsVersion.Parse(version).ToString());

		// It's not split (a 15 MiB string of dots allocated 290 MiB)
		[Fact]
		public void AVeryLongDepsJsonVersionIsInvalid() => Assert.Equal("", DepsVersion.Parse(new string('.', 10000000)).ToString());

		static FxReference CreateRef(string version, DotNetRollForward rollForward, bool preferRelease = true) {
			var fx = new FxReference { Name = "Microsoft.NETCore.App", PreferRelease = preferRelease };
			fx.SetVersion(version);
			fx.SetRollForward(rollForward);
			return fx;
		}

		static string Resolve(string version, DotNetRollForward rollForward, params string[] installed) =>
			Resolve(CreateRef(version, rollForward), installed);

		static string Resolve(FxReference fx, params string[] installed) {
			var list = installed.Select(s => { Assert.True(FxVersion.TryParse(s, out var v)); return v; }).ToList();
			return FrameworkResolver.ResolveFrameworkReferenceFromVersionList(list, fx).ToString();
		}

		static readonly string[] installed = ["6.0.5", "6.0.36", "6.1.1", "6.1.2", "6.2.0", "8.0.1", "8.0.33", "9.0.0-rc.1", "9.0.22", "10.0.0-preview.1"];

		// Expected values from the host's rules, see https://learn.microsoft.com/dotnet/core/versions/selection
		[Theory]
		[InlineData("6.0.0", DotNetRollForward.Minor, "6.0.36")]
		[InlineData("6.0.6", DotNetRollForward.Minor, "6.0.36")]
		[InlineData("6.0.37", DotNetRollForward.Minor, "6.1.2")]
		[InlineData("6.0.0", DotNetRollForward.LatestPatch, "6.0.36")]
		[InlineData("6.0.37", DotNetRollForward.LatestPatch, "")]
		[InlineData("6.0.0", DotNetRollForward.LatestMinor, "6.2.0")]
		[InlineData("6.3.0", DotNetRollForward.Minor, "")]
		[InlineData("6.3.0", DotNetRollForward.Major, "8.0.33")]
		[InlineData("6.0.0", DotNetRollForward.Major, "6.0.36")]
		[InlineData("7.0.0", DotNetRollForward.Major, "8.0.33")]
		[InlineData("6.0.0", DotNetRollForward.LatestMajor, "9.0.22")]
		[InlineData("6.0.5", DotNetRollForward.Disable, "")]
		[InlineData("9.0.0", DotNetRollForward.Minor, "9.0.22")]
		public void RollForwardSelectsTheVersionTheHostSelects(string version, DotNetRollForward rollForward, string expected) =>
			Assert.Equal(expected, Resolve(version, rollForward, installed));

		// A release version prefers release versions, a pre-release version doesn't roll to the latest patch
		[Fact]
		public void PreReleaseVersionsAreOnlyUsedIfNoReleaseVersionMatches() {
			Assert.Equal("9.0.22", Resolve("9.0.0", DotNetRollForward.LatestMajor, installed));
			Assert.Equal("10.0.0-preview.1", Resolve("9.0.23", DotNetRollForward.LatestMajor, installed));
			Assert.Equal("10.0.0-preview.1", Resolve(CreateRef("9.0.0", DotNetRollForward.LatestMajor, preferRelease: false), installed));
			// A pre-release reference (it doesn't prefer release versions) doesn't roll to the latest patch
			Assert.Equal("9.0.0-rc.1", Resolve(CreateRef("9.0.0-preview.1", DotNetRollForward.Minor, preferRelease: false), installed));
		}

		[Fact]
		public void TheHostRidListOfLinuxIsUsed() {
			Assert.Equal(new[] { "linux-x64", "linux", "unix-x64", "unix", "any" }, RuntimeIdentifier.Parse("linux-x64").GetHostRids());
			Assert.Equal(new[] { "linux-musl-arm64", "linux-musl", "linux-arm64", "linux", "unix-arm64", "unix", "any" }, RuntimeIdentifier.Parse("linux-musl-arm64").GetHostRids());
			Assert.Equal(new[] { "ubuntu.22.04-x64", "ubuntu.22.04", "linux-x64", "linux", "unix-x64", "unix", "any" }, RuntimeIdentifier.Parse("ubuntu.22.04-x64").GetHostRids());
		}

		[Fact]
		public void TheHostRidListOfOtherOperatingSystemsIsUsed() {
			Assert.Equal(new[] { "win-x86", "win", "any" }, RuntimeIdentifier.Parse("win-x86").GetHostRids());
			Assert.Equal(new[] { "osx-arm64", "osx", "unix-arm64", "unix", "any" }, RuntimeIdentifier.Parse("osx-arm64").GetHostRids());
			// The Android host has no "android" RID (the RID option is first)
			Assert.Equal(new[] { "android-arm64", "android", "linux-bionic-arm64", "linux-bionic", "linux-arm64", "linux", "unix-arm64", "unix", "any" }, RuntimeIdentifier.Parse("android-arm64").GetHostRids());
			Assert.Equal(new[] { "linux-bionic-arm64", "linux-bionic", "linux-arm64", "linux", "unix-arm64", "unix", "any" }, RuntimeIdentifier.Parse("linux-bionic-arm64").GetHostRids());
			Assert.Equal(new[] { "freebsd-x64", "freebsd", "unix-x64", "unix", "any" }, RuntimeIdentifier.Parse("freebsd-x64").GetHostRids());
			Assert.Equal(new[] { "win", "any" }, RuntimeIdentifier.Parse("win").GetHostRids());
			// An OS that has no host RID list (eg. illumos) is a Unix
			var illumos = RuntimeIdentifier.Parse("illumos-x64");
			Assert.Equal("illumos-x64", illumos.ToString());
			Assert.Equal(new[] { "illumos-x64", "illumos", "unix-x64", "unix", "any" }, illumos.GetHostRids());
		}

		// Only Linux has a distro RID (/etc/os-release), the other OSes use their portable OS name
		[Theory]
		[InlineData(nameof(HostOS.Windows), "win")]
		[InlineData(nameof(HostOS.MacOS), "osx")]
		[InlineData(nameof(HostOS.FreeBSD), "freebsd")]
		[InlineData(nameof(HostOS.Other), "unix")]
		public void TheOSRidOfOtherOSesIsThePortableOS(string os, string expected) =>
			Assert.Equal(expected, HostEnvironment.GetOSRid(new HostSettings { TestHooks = new HostTestHooks { OS = (HostOS)Enum.Parse(typeof(HostOS), os) } }));

		[Theory]
		[InlineData("Disable", DotNetRollForward.Disable)]
		[InlineData("latestpatch", DotNetRollForward.LatestPatch)]
		[InlineData("LATESTMAJOR", DotNetRollForward.LatestMajor)]
		public void RollForwardNamesAreCaseInsensitive(string name, DotNetRollForward expected) {
			Assert.True(RuntimeConfig.TryParseRollForward(name, out var value));
			Assert.Equal(expected, value);
		}

		// The factory's app search has a read budget (a hostile directory's apps can have big deps.json files): a file
		// that doesn't fit isn't read, and it's read again when the budget is removed (it's not cached as missing)
		[Fact]
		public void TheJsonFileCacheReadsAtMostItsBudget() {
			using var temp = new TempDirectory();
			var json = "{\"a\": \"" + new string('x', 90) + "\"}";
			var files = new[] { temp.GetPath("1.json"), temp.GetPath("2.json"), temp.GetPath("3.json") };
			foreach (var file in files)
				File.WriteAllText(file, json);
			var cache = new JsonFileCache { ReadBudget = 250 };
			Assert.NotNull(cache.Read(files[0]));
			Assert.NotNull(cache.Read(files[1]));
			Assert.Equal(250 - 2 * json.Length, cache.ReadBudget);
			Assert.Null(cache.Read(files[2]));
			// A cached file doesn't cost anything
			Assert.Null(cache.Read(files[2]));
			cache.RemoveReadBudget();
			Assert.Null(cache.ReadBudget);
			Assert.NotNull(cache.Read(files[2]));
		}

		// The satellite fallback's culture directory: the casing of CultureInfo.Name, also for a name that isn't a known
		// culture (CultureInfo.GetCultureInfo() would cache each one for the life of the process)
		[Fact]
		public void ACulturesNameHasTheCasingOfCultureInfoName() {
			var wrong = new System.Collections.Generic.List<string>();
			foreach (var culture in System.Globalization.CultureInfo.GetCultures(System.Globalization.CultureTypes.AllCultures)) {
				var name = culture.Name;
				foreach (var input in new[] { name, name.ToUpperInvariant(), name.ToLowerInvariant() }) {
					if (DotNetAssemblyResolver.GetCultureInfoName(input) != name)
						wrong.Add(input + " -> " + DotNetAssemblyResolver.GetCultureInfoName(input) + ", expected " + name);
				}
			}
			Assert.Empty(wrong);
			// The names don't follow the rules, compared with .NET's (the runtime of the apps, the casing only matters on
			// Linux). .NET Framework's NLS keeps the input's casing of en-US-POSIX, Mono doesn't have it.
			foreach (var name in Environment.Version.Major >= 5 ? new[] { "zh-chs", "ZH-cht", "en-us-posix" } : []) {
				System.Globalization.CultureInfo culture;
				try {
					culture = System.Globalization.CultureInfo.GetCultureInfo(name);
				}
				catch (ArgumentException) {
					continue;
				}
				Assert.Equal(culture.Name, DotNetAssemblyResolver.GetCultureInfoName(name));
			}
			Assert.Equal("de-DE", DotNetAssemblyResolver.GetCultureInfoName("DE-de"));
			Assert.Equal("zh-Hant-TW", DotNetAssemblyResolver.GetCultureInfoName("ZH-HANT-tw"));
			Assert.Equal("es-419", DotNetAssemblyResolver.GetCultureInfoName("ES-419"));
			Assert.Equal("qq-1a", DotNetAssemblyResolver.GetCultureInfoName("QQ-1A"));
			Assert.Equal("en-x-abcd", DotNetAssemblyResolver.GetCultureInfoName("EN-X-ABCD"));
			// A variant (5-8 letters) and a 3-letter subtag are lowercase
			Assert.Equal("ca-ES-valencia", DotNetAssemblyResolver.GetCultureInfoName("CA-es-VALENCIA"));
			Assert.Equal("zh-yue-HK", DotNetAssemblyResolver.GetCultureInfoName("ZH-YUE-hk"));
		}

		// The host stores a configProperties value that isn't a string as its JSON text, and the
		// dev config's value wins: [true] isn't "true"
		[Fact]
		public void AConfigPropertyThatIsNotAStringIsItsJsonText() {
			using var temp = new TempDirectory();
			var path = temp.GetPath("app.runtimeconfig.json");
			var devPath = temp.GetPath("app.runtimeconfig.dev.json");
			File.WriteAllText(devPath, @"{""runtimeOptions"": {""configProperties"": {""System.Runtime.Loader.UseRidGraph"": [true],
					""o"": {""a"": [1.5, null, false, {}], ""b\""\\"": ""\u0001\n\u00e9/""}}}}}");
			File.WriteAllText(path, @"{""runtimeOptions"": {""configProperties"": {""System.Runtime.Loader.UseRidGraph"": true, ""n"": -1e5, ""s"": ""x""}}}");
			var config = RuntimeConfig.Read(path, devPath, new HostSettings { UseEnvironmentVariables = false });
			Assert.True(config.IsValid);
			Assert.Equal("[true]", config.Properties["System.Runtime.Loader.UseRidGraph"]);
			Assert.Equal("{\"a\":[1.5,null,false,{}],\"b\\\"\\\\\":\"\\u0001\\n\u00e9/\"}", config.Properties["o"]);
			// dnlib keeps a number's text (the host writes its double: -100000.0), dnlib only compares "true"
			Assert.Equal("-1e5", config.Properties["n"]);
			Assert.Equal("x", config.Properties["s"]);
		}

		static RuntimeConfig ReadConfig(string json, HostOS os = HostOS.Linux, string arch = "x64", Dictionary<string, string>? env = null, string? devJson = null) {
			using var temp = new TempDirectory();
			var path = temp.GetPath("app.runtimeconfig.json");
			var devPath = temp.GetPath("app.runtimeconfig.dev.json");
			File.WriteAllText(path, json);
			if (devJson is not null)
				File.WriteAllText(devPath, devJson);
			var settings = new HostSettings {
				UseEnvironmentVariables = env is not null,
				EnvironmentVariables = name => env is not null && env.TryGetValue(name, out var value) ? value : null,
				TestHooks = new HostTestHooks { OS = os, OSArchitecture = arch },
			};
			return RuntimeConfig.Read(path, devPath, settings);
		}

		static string Settings(FxReference fx) => $"{fx.CompatibilityRange}{(fx.RollToHighestVersion ? " highest" : "")}{(fx.ApplyPatches ? "" : " no-patches")}";

		static string Fx(string runtimeOptions, string fxOptions = "") =>
			"{\"runtimeOptions\": {" + runtimeOptions + (runtimeOptions.Length == 0 ? "" : ", ") +
			"\"framework\": {\"name\": \"Microsoft.NETCore.App\", \"version\": \"8.0.0\"" + (fxOptions.Length == 0 ? "" : ", ") + fxOptions + "}}}";

		// The legacy settings that .NET 12's host removed, the .NET 10 host's order: defaults, DOTNET_ROLL_FORWARD_ON_NO_CANDIDATE_FX,
		// runtimeOptions, the framework reference, DOTNET_ROLL_FORWARD, the override
		[Theory]
		[InlineData("", "", "Minor")]
		[InlineData("\"rollForwardOnNoCandidateFx\": 0", "", "Patch")]
		[InlineData("\"rollForwardOnNoCandidateFx\": 1", "", "Minor")]
		[InlineData("\"rollForwardOnNoCandidateFx\": 2", "", "Major")]
		[InlineData("\"rollForwardOnNoCandidateFx\": 3", "", "Exact")]
		[InlineData("\"rollForwardOnNoCandidateFx\": -1", "", "Exact")]
		[InlineData("", "\"rollForwardOnNoCandidateFx\": 2", "Major")]
		[InlineData("\"rollForwardOnNoCandidateFx\": 0", "\"rollForwardOnNoCandidateFx\": 2", "Major")]
		[InlineData("\"applyPatches\": false", "", "Minor no-patches")]
		[InlineData("\"applyPatches\": \"false\"", "", "Minor no-patches")]
		[InlineData("\"applyPatches\": 1", "", "Minor no-patches")]
		[InlineData("\"applyPatches\": true", "", "Minor")]
		[InlineData("\"rollForwardOnNoCandidateFx\": 0, \"applyPatches\": false", "", "Patch no-patches")]
		[InlineData("\"applyPatches\": false", "\"applyPatches\": true", "Minor")]
		[InlineData("\"rollForward\": \"LatestMajor\"", "", "Major highest")]
		// rollForward can't be used with rollForwardOnNoCandidateFx or applyPatches
		[InlineData("\"rollForward\": \"Major\", \"applyPatches\": false", "", null)]
		[InlineData("\"rollForward\": \"Major\"", "\"rollForwardOnNoCandidateFx\": 2", null)]
		[InlineData("\"applyPatches\": false", "\"rollForward\": \"LatestPatch\"", null)]
		[InlineData("\"rollForward\": \"Major\"", "\"applyPatches\": false", null)]
		public void TheLegacyRollForwardSettingsAreRead(string runtimeOptions, string fxOptions, string? expected) {
			var config = ReadConfig(Fx(runtimeOptions, fxOptions));
			Assert.Equal(expected is not null, config.IsValid);
			if (expected is not null)
				Assert.Equal(expected, Settings(config.Frameworks.Single()));
		}

		[Fact]
		public void TheRollForwardVariablesWinOverTheLegacySettings() {
			var env = new Dictionary<string, string> { ["DOTNET_ROLL_FORWARD_ON_NO_CANDIDATE_FX"] = "2" };
			Assert.Equal("Major", Settings(ReadConfig(Fx(""), env: env).Frameworks.Single()));
			Assert.Equal("Patch", Settings(ReadConfig(Fx("\"rollForwardOnNoCandidateFx\": 0"), env: env).Frameworks.Single()));
			env["DOTNET_ROLL_FORWARD_ON_NO_CANDIDATE_FX"] = "x";
			Assert.Equal("Minor", Settings(ReadConfig(Fx(""), env: env).Frameworks.Single()));
			env["DOTNET_ROLL_FORWARD"] = "LatestMinor";
			Assert.Equal("Minor highest no-patches", Settings(ReadConfig(Fx("", "\"rollForwardOnNoCandidateFx\": 2, \"applyPatches\": false"), env: env).Frameworks.Single()));
		}

		// The dev config and the config are one config: rollForward in one and applyPatches in the other is invalid
		[Fact]
		public void TheDevConfigsLegacySettingsAreChecked() {
			Assert.False(ReadConfig(Fx("\"applyPatches\": false"), devJson: "{\"runtimeOptions\": {\"rollForward\": \"Major\"}}").IsValid);
			Assert.Equal("Major no-patches", Settings(ReadConfig(Fx("\"applyPatches\": false"), devJson: "{\"runtimeOptions\": {\"rollForwardOnNoCandidateFx\": 2}}").Frameworks.Single()));
		}

		// A value that isn't an integer that fits in an int is ignored (the host reads a value of any type as an
		// integer: eg. a string's length on Linux)
		[Theory]
		[InlineData("2.0")]
		[InlineData("1e0")]
		[InlineData("4294967298")]
		[InlineData("[1, 2]")]
		[InlineData("{\"a\": 1}")]
		[InlineData("true")]
		[InlineData("null")]
		[InlineData("\"2\"")]
		public void RollForwardOnNoCandidateFxThatIsNotAnIntegerIsIgnored(string value) {
			Assert.Equal("Minor", Settings(ReadConfig(Fx("\"rollForwardOnNoCandidateFx\": " + value)).Frameworks.Single()));
			Assert.Equal("Patch", Settings(ReadConfig(Fx("\"rollForwardOnNoCandidateFx\": 0", "\"rollForwardOnNoCandidateFx\": " + value)).Frameworks.Single()));
			// It's still a legacy setting that can't be used with rollForward
			Assert.False(ReadConfig(Fx("\"rollForward\": \"Major\", \"rollForwardOnNoCandidateFx\": " + value)).IsValid);
		}

		// applyPatches=false: no patch roll forward; LatestPatch with a release version is Disable, a pre-release
		// version still rolls to another pre-release
		[Theory]
		[InlineData("6.0.5", DotNetRollForward.Minor, "6.0.5")]
		[InlineData("6.0.0", DotNetRollForward.Minor, "6.0.5")]
		[InlineData("6.0.6", DotNetRollForward.LatestPatch, "")]
		[InlineData("7.0.0", DotNetRollForward.Major, "8.0.1")]
		[InlineData("6.0.0", DotNetRollForward.LatestMajor, "9.0.22")]
		public void ApplyPatchesFalseDoesNotRollToTheLatestPatch(string version, DotNetRollForward rollForward, string expected) {
			var fx = CreateRef(version, rollForward);
			fx.ApplyPatches = false;
			Assert.Equal(expected, Resolve(fx, installed));
		}

		[Fact]
		public void AnApplyPatchesFalseReferenceIsMerged() {
			var a = CreateRef("8.0.1", DotNetRollForward.Minor);
			var b = CreateRef("8.0.1", DotNetRollForward.Minor);
			b.ApplyPatches = false;
			Assert.False(a.SameAs(b));
			a.MergeRollForwardSettingsFrom(b);
			Assert.False(a.ApplyPatches);
			Assert.True(a.SameAs(b));

			var patch = CreateRef("8.0.1", DotNetRollForward.LatestPatch);
			var higher = CreateRef("8.0.2", DotNetRollForward.Minor).Version;
			Assert.True(patch.IsCompatibleWithHigherVersion(higher));
			patch.ApplyPatches = false;
			Assert.False(patch.IsCompatibleWithHigherVersion(higher));
		}

		[Fact]
		public void AnUnknownRollForwardNameIsInvalid() => Assert.False(RuntimeConfig.TryParseRollForward("Patch", out _));

		[Theory]
		[InlineData(null, "1.0.0.0", true)]
		[InlineData("1.2.3.4", "1.2.3.4", true)]
		[InlineData("1.2.3.4", "1.2.3.5", true)]
		[InlineData("1.2.3.4", "2.0.0.0", true)]
		[InlineData("1.2.3.4", "1.2.3.3", false)]
		[InlineData("8.0.0.0", "4.2.0.0", false)]
		[InlineData("1.2", "1.2.0.0", true)]
		[InlineData("1.2", "1.1.9.9", false)]
		// 65535 is a missing number (a reference without a version is 65535.65535.65535.65535)
		[InlineData("65535.65535.65535.65535", "1.0.0.0", true)]
		[InlineData("10.0.65535.65535", "10.0.0.0", true)]
		[InlineData("10.0.65535.65535", "9.0.0.0", false)]
		[InlineData("1.0.0.0", "1.0.65535.65535", false)]
		[InlineData("1.0.65535.65535", "1.0.65535.65535", true)]
		public void TheFoundVersionMustBeTheRequestedVersionOrHigher(string? requested, string found, bool expected) =>
			Assert.Equal(expected, DotNetAssemblyResolver.IsCompatibleVersion(requested is null ? null : new System.Version(requested), new System.Version(found)));

		// A found assembly without a version isn't compatible with a requested version
		[Fact]
		public void AFoundAssemblyWithoutAVersionIsNotCompatible() {
			Assert.False(DotNetAssemblyResolver.IsCompatibleVersion(new System.Version(1, 0, 0, 0), null));
			Assert.True(DotNetAssemblyResolver.IsCompatibleVersion(null, null));
		}

		// The JSON text of a config property that isn't a string escapes the control chars like JSON
		[Fact]
		public void AConfigPropertysJsonTextEscapesControlChars() {
			var config = ReadConfig("{\"runtimeOptions\": {\"configProperties\": {\"o\": [\"\\b\\f\\r\\t\"]}}}");
			Assert.True(config.IsValid);
			Assert.Equal("[\"\\b\\f\\r\\t\"]", config.Properties["o"]);
		}

		// runtimeOptions can be null (nothing is set), any other value that isn't an object is invalid
		[Theory]
		[InlineData("null", true)]
		[InlineData("{}", true)]
		[InlineData("1", false)]
		[InlineData("[]", false)]
		public void RuntimeOptionsMustBeAnObjectOrNull(string runtimeOptions, bool valid) {
			var config = ReadConfig("{\"runtimeOptions\": " + runtimeOptions + "}");
			Assert.Equal(valid, config.IsValid);
			Assert.Empty(config.Frameworks);
		}

		// additionalProbingPaths is a string or an array of strings, the dev config's paths are after the config's paths
		[Fact]
		public void AdditionalProbingPathsIsAStringOrAnArrayOfStrings() {
			var config = ReadConfig("{\"runtimeOptions\": {\"additionalProbingPaths\": \"p1\"}}", devJson: "{\"runtimeOptions\": {\"additionalProbingPaths\": [\"d1\", \"d2\"]}}");
			Assert.True(config.IsValid);
			Assert.Equal(new[] { "p1", "d1", "d2" }, config.ProbePaths);

			Assert.False(ReadConfig("{\"runtimeOptions\": {\"additionalProbingPaths\": [\"p1\", 1]}}").IsValid);
			Assert.False(ReadConfig("{\"runtimeOptions\": {\"additionalProbingPaths\": 1}}").IsValid);
		}

		// applyPatches in the dev config and rollForward in the config's runtimeOptions is invalid
		[Fact]
		public void RollForwardAfterTheDevConfigsApplyPatchesIsInvalid() =>
			Assert.False(ReadConfig(Fx("\"rollForward\": \"Major\""), devJson: "{\"runtimeOptions\": {\"applyPatches\": false}}").IsValid);

		// A rollForward value that isn't a string is invalid
		[Fact]
		public void ARollForwardValueThatIsNotAStringIsInvalid() {
			Assert.False(ReadConfig(Fx("\"rollForward\": 1")).IsValid);
			Assert.False(RuntimeConfig.TryParseRollForward(null, out _));
		}

		// Invalid framework references: an unknown rollForward name, an entry of "frameworks" without a name, a
		// repeated name, and includedFrameworks (of a self-contained app) that isn't an array or that is used with
		// framework references
		[Theory]
		[InlineData("\"framework\": {\"name\": \"A\", \"version\": \"8.0.0\", \"rollForward\": \"Patch\"}")]
		[InlineData("\"frameworks\": [{\"version\": \"8.0.0\"}]")]
		[InlineData("\"frameworks\": [{\"name\": \"A\", \"version\": \"8.0.0\"}, {\"name\": \"A\", \"version\": \"9.0.0\"}]")]
		[InlineData("\"includedFrameworks\": 1")]
		[InlineData("\"framework\": {\"name\": \"A\", \"version\": \"8.0.0\"}, \"includedFrameworks\": [{\"name\": \"B\", \"version\": \"8.0.0\"}]")]
		public void InvalidFrameworkReferencesAreInvalid(string runtimeOptions) =>
			Assert.False(ReadConfig("{\"runtimeOptions\": {" + runtimeOptions + "}}").IsValid);

		// The host's append_path() only joins the strings: an empty string is the other one
		[Fact]
		public void DepsJsonPathsAreJoinedLikeTheHost() {
			var sep = Path.DirectorySeparatorChar.ToString();
			Assert.Equal("a", DepsJson.Join("a", ""));
			Assert.Equal("b", DepsJson.Join("", "b"));
			Assert.Equal("a" + sep + "b", DepsJson.Join("a", "b"));
			Assert.Equal("a" + sep + "b", DepsJson.Join("a" + sep, "b"));
			Assert.Null(DepsJson.Combine("", "b"));
		}

		// The host's get_directory(): repeated separators at the end and before the file name are removed
		[Fact]
		public void TheHostDirectoryOfAPathHasOneSeparatorAtTheEnd() {
			var sep = Path.DirectorySeparatorChar.ToString();
			Assert.Equal("a" + sep, DepsJson.GetHostDirectory("a" + sep + sep + "b" + sep + sep));
			Assert.Equal("x.dll" + sep, DepsJson.GetHostDirectory("x.dll"));
		}

		// A deps.json file that exists is read
		[Fact]
		public void ADepsJsonFileIsRead() {
			using var temp = new TempDirectory();
			var path = temp.GetPath("app.deps.json");
			File.WriteAllText(path, @"{""runtimeTarget"": ""t"", ""targets"": {""t"": {""L/1"": {""runtime"": {""lib/a.dll"": {}, ""lib/noext"": {}, """": {}}}}},
					""libraries"": {""L/1"": {""type"": ""Package"", ""path"": ""l/1""}}}");
			var deps = DepsJson.Read(path, true, new[] { "any" }, null, null);
			Assert.True(deps.Exists);
			Assert.True(deps.IsValid);
			var entries = deps.GetEntries(DepsAssetType.Runtime);
			Assert.Equal(new[] { "a", "noext", "" }, entries.Select(a => a.Asset.Name));
			Assert.All(entries, a => Assert.Equal("package", a.LibraryType));
			Assert.Null(entries[0].ToLibraryPackagePath(""));
			Assert.Equal(Path.Combine("base", "l", "1", "lib", "a.dll"), entries[0].ToLibraryPackagePath("base"));
		}

		// The host lowercases a library type: on Windows U+0130 is 'i' (a UTF-16 char), elsewhere it's not ASCII
		[Fact]
		public void ALibraryTypeIsLowercasedLikeTheHost() {
			var json = JsonReader.TryParse(Encoding.UTF8.GetBytes("{\"runtimeTarget\": \"t\", \"targets\": {\"t\": {\"L/1\": {\"runtime\": {\"a.dll\": {}}}}}, \"libraries\": {\"L/1\": {\"type\": \"PROJECT\\u0130\"}}}"));
			var deps = DepsJson.Read("unused.deps.json", json, true, new[] { "any" }, null, null);
			var expected = Path.DirectorySeparatorChar == '\\' ? "projecti" : "project\u0130";
			Assert.Equal(expected, Assert.Single(deps.GetEntries(DepsAssetType.Runtime)).LibraryType);
		}

		// Without "runtimes", the RID fallback graph is empty
		[Fact]
		public void ADepsJsonFileWithoutRuntimesHasAnEmptyRidGraph() =>
			Assert.Empty(DepsJson.ReadRidFallbackGraph(JsonReader.TryParse(Encoding.UTF8.GetBytes("{\"runtimes\": 1}"))!));

		// A library value in "libraries" and a runtimeTargets value that isn't an object is invalid, and so is a
		// runtimeTargets asset without assetType or rid
		[Theory]
		[InlineData("{\"runtimeTargets\": {\"a.dll\": 1}}", "{\"type\": \"package\"}")]
		[InlineData("{\"runtimeTargets\": {\"a.dll\": {\"rid\": \"any\"}}}", "{\"type\": \"package\"}")]
		[InlineData("{\"runtimeTargets\": {\"a.dll\": {\"assetType\": \"runtime\"}}}", "{\"type\": \"package\"}")]
		[InlineData("{\"runtime\": {\"a.dll\": {}}}", "1")]
		public void InvalidDepsJsonLibrariesAreInvalid(string target, string library) {
			var text = "{\"runtimeTarget\": \"t\", \"targets\": {\"t\": {\"L/1\": " + target + "}}, \"libraries\": {\"L/1\": " + library + "}}";
			var deps = DepsJson.Read("unused.deps.json", JsonReader.TryParse(Encoding.UTF8.GetBytes(text)), true, new[] { "any" }, null, null);
			Assert.False(deps.IsValid);
			Assert.Empty(deps.GetEntries(DepsAssetType.Runtime));
		}

		// A target package that isn't an object is invalid also if RID-specific assets aren't used
		[Fact]
		public void ATargetPackageThatIsNotAnObjectIsInvalid() {
			var text = "{\"runtimeTarget\": \"t\", \"targets\": {\"t\": {\"L/1\": 1}}}";
			Assert.False(DepsJson.Read("unused.deps.json", JsonReader.TryParse(Encoding.UTF8.GetBytes(text)), false, null, null, null).IsValid);
		}

		// The binder compares names without case (dotless i and long s are I and S): equal names have the same
		// hash. Fixed: the hash was h * 31 + c, and "AA" and "B\"" had the same hash, so every name made of 10
		// such parts (1024 names) had the same hash and a dictionary of them was a list.
		[Fact]
		public void BinderNamesThatAreEqualHaveTheSameHashAndOthersDoNot() {
			var comparer = BinderNameComparer.Instance;
			Assert.True(comparer.Equals("System.Private.CoreLib", "SYSTEM.PR\u0131VATE.CORELIB"));
			Assert.Equal(comparer.GetHashCode("System.Private.CoreLib"), comparer.GetHashCode("SYSTEM.PR\u0131VATE.CORELIB"));
			Assert.Equal(comparer.GetHashCode("Lib\u017F"), comparer.GetHashCode("LIBS"));

			var names = new List<string>();
			for (int bits = 0; bits < 1024; bits++) {
				var sb = new StringBuilder();
				for (int i = 0; i < 10; i++)
					sb.Append((bits & (1 << i)) != 0 ? "AA" : "B\"");
				names.Add(sb.ToString());
			}
			Assert.InRange(names.Select(comparer.GetHashCode).Distinct().Count(), 1000, 1024);
		}
	}
}
