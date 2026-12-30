// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb.Symbols;

namespace dnlib.DotNet.Pdb.WindowsPdb {
	/// <summary>
	/// A field of a VB state machine that's stored as a local in a Windows PDB
	/// </summary>
	readonly struct VisualBasicHoistedLocal {
		/// <summary>The number at the end of the name: the index of its scope in the custom debug info</summary>
		public readonly int Index;
		public readonly string Name;
		/// <summary>The local's index in the PDB. It's the same number as <see cref="Index"/>, but old compilers write 0.</summary>
		public readonly int Slot;
		public VisualBasicHoistedLocal(int index, string name, int slot) {
			Index = index;
			Name = name;
			Slot = slot;
		}
	}

	/// <summary>
	/// The locals of a VB iterator or async method are fields of its state machine type. A portable PDB has the scopes of
	/// these fields (<see cref="PdbStateMachineHoistedLocalScopesCustomDebugInfo"/>). In a Windows PDB they're locals of the
	/// MoveNext method with the field's name, eg. <c>$VB$ResumableLocal_name$0</c>, in a scope with the same code.
	/// C# uses the same custom debug info in both kinds of PDBs.
	/// </summary>
	sealed class VisualBasicHoistedLocals {
		readonly Dictionary<PdbScope, List<VisualBasicHoistedLocal>> scopeToLocals = [];
		readonly HashSet<int> indexes = [];

		public bool TryGetLocals(PdbScope scope, [NotNullWhen(true)] out List<VisualBasicHoistedLocal>? locals) =>
			scopeToLocals.TryGetValue(scope, out locals);

		/// <summary>
		/// Returns <c>true</c> if it's the name of a hoisted local and this instance has the locals with its index
		/// </summary>
		public bool HasLocal(string name) => TryGetIndex(name, out int index) && indexes.Contains(index);

		/// <summary>
		/// Creates the custom debug info from the locals of a Windows PDB. Returns <c>null</c> if there are no hoisted locals.
		/// </summary>
		/// <param name="rootScope">Root scope of the method</param>
		/// <param name="body">The method's body</param>
		/// <param name="isEndInclusive"><c>true</c> if the end of a scope is the last offset in the scope</param>
		public static PdbStateMachineHoistedLocalScopesCustomDebugInfo? Read(SymbolScope rootScope, CilBody body, bool isEndInclusive) {
			List<VisualBasicHoistedLocal>? locals = null;
			HashSet<string>? names = null;
			Dictionary<int, KeyValuePair<long, long>>? ranges = null;
			var stack = new Stack<SymbolScope>();
			stack.Push(rootScope);
			while (stack.Count != 0) {
				var scope = stack.Pop();
				var scopeLocals = scope.Locals;
				for (int i = 0; i < scopeLocals.Count; i++) {
					var name = scopeLocals[i].Name;
					if (!TryGetIndex(name, out int index))
						continue;
					locals ??= [];
					names ??= new(StringComparer.Ordinal);
					ranges ??= [];
					long start = scope.StartOffset, end = scope.EndOffset + (isEndInclusive ? 1L : 0);
					// Old compilers use the same number more than once in a method, but there's only one scope for each number
					if (ranges.TryGetValue(index, out var range)) {
						start = Math.Min(start, range.Key);
						end = Math.Max(end, range.Value);
					}
					ranges[index] = new(start, end);
					if (names.Add(name))
						locals.Add(new VisualBasicHoistedLocal(index, name, scopeLocals[i].Index));
				}
				var children = scope.Children;
				for (int i = children.Count - 1; i >= 0; i--)
					stack.Push(children[i]);
			}
			if (locals is null || ranges is null)
				return null;

			// The fields without a name in the source code also have a number, so there are a few gaps. Ignore a big number in an
			// invalid file, it would use a lot of memory.
			int maxCount = 256 + 16 * locals.Count;
			var info = new PdbStateMachineHoistedLocalScopesCustomDebugInfo();
			int offsetsSorted = 0;
			foreach (var kv in ranges) {
				if (kv.Key >= maxCount || !TryCreateScope(body, kv.Value.Key, kv.Value.Value, ref offsetsSorted, out var scope))
					continue;
				while (info.Scopes.Count <= kv.Key)
					info.Scopes.Add(new StateMachineHoistedLocalScope());
				info.Scopes[kv.Key] = scope;
			}
			if (info.Scopes.Count == 0)
				return null;
			info.VisualBasicLocals = [.. locals];
			return info;
		}

		static bool TryCreateScope(CilBody body, long start, long end, ref int offsetsSorted, out StateMachineHoistedLocalScope scope) {
			scope = default;
			if (start < 0 || end < start || end > uint.MaxValue)
				return false;
			var startInstr = PdbUtils.GetEndInstruction(body.Instructions, (uint)start, ref offsetsSorted);
			// An empty scope at the end of the method can't be used
			if (startInstr is null)
				return false;
			scope = new StateMachineHoistedLocalScope(startInstr, PdbUtils.GetEndInstruction(body.Instructions, (uint)end, ref offsetsSorted));
			return true;
		}

		/// <summary>
		/// Returns <c>null</c> if it's not a MoveNext method with hoisted locals
		/// </summary>
		/// <param name="method">Method</param>
		/// <param name="info">Its hoisted locals</param>
		/// <param name="body">Its body</param>
		/// <param name="rootScope">The root scope. It's replaced with a new root scope that also has the hoisted locals' scopes.
		/// The user's scopes aren't changed.</param>
		/// <param name="steps">Number of scopes that were checked in all methods</param>
		/// <param name="error">Called if there's an error</param>
		/// <param name="warning">Called once if the scopes of some locals are invalid</param>
		public static VisualBasicHoistedLocals? Create(MethodDef method, PdbStateMachineHoistedLocalScopesCustomDebugInfo info, CilBody body, ref PdbScope rootScope, ref long steps, Action<string, object?[]> error, Action<string, object?[]> warning) {
			var indexToLocals = GetLocals(method, info);
			var offsets = new Dictionary<Instruction, uint>();
			uint offset = 0;
			foreach (var instr in body.Instructions) {
				if (instr is null)
					continue;
				offsets[instr] = offset;
				offset += (uint)instr.GetSize();
			}
			var builder = new ScopeBuilder(offsets, offset);

			// The writer reports invalid scopes
			if (!builder.TryClone(rootScope, 0, out var newRoot))
				return null;

			var result = new VisualBasicHoistedLocals();
			string? invalidName = null;
			int invalidCount = 0;
			for (int i = 0; i < info.Scopes.Count; i++) {
				var hoistedScope = info.Scopes[i];
				if (hoistedScope.IsSynthesizedLocal || !indexToLocals.TryGetValue(i, out var hoistedLocals))
					continue;
				if (!builder.TryGetRange(hoistedScope.Start, hoistedScope.End, out var range)) {
					invalidName ??= hoistedLocals[0].Name;
					invalidCount++;
					continue;
				}
				// Each local searches the scopes, so it's slow if an invalid file has many of both
				if (steps > MaxSteps) {
					error("Too many scopes, some of the hoisted locals aren't written. Method {0} ({1:X8})", [method, method.MDToken.Raw]);
					break;
				}
				var scope = builder.GetOrCreate(newRoot, hoistedScope.Start, hoistedScope.End, range, ref steps);
				if (!result.scopeToLocals.TryGetValue(scope, out var locals))
					result.scopeToLocals.Add(scope, locals = []);
				locals.AddRange(hoistedLocals);
				result.indexes.Add(i);
			}
			// All of them are invalid if the body was replaced, so there's only one warning
			if (invalidName is not null) {
				warning("The scopes of {0} hoisted locals (eg. {1}) are invalid, maybe an instruction was removed from the body. The locals aren't written. Method {2} ({3:X8})",
					[invalidCount, invalidName, method, method.MDToken.Raw]);
			}
			rootScope = newRoot;
			return result;
		}

		// The hoisted locals of every index. Their names are the names of the fields. A debugger can't find a local if there's no
		// field with its name, but it's still written if that's what was read (eg. an obfuscator renamed the field).
		static Dictionary<int, List<VisualBasicHoistedLocal>> GetLocals(MethodDef method, PdbStateMachineHoistedLocalScopesCustomDebugInfo info) {
			var indexToFields = new Dictionary<int, List<VisualBasicHoistedLocal>>();
			var fieldNames = new HashSet<string>(StringComparer.Ordinal);
			if (method.DeclaringType is TypeDef stateMachineType) {
				foreach (var field in stateMachineType.Fields) {
					if (field is not null && TryGetIndex(field.Name, out int index) && fieldNames.Add(field.Name))
						Add(indexToFields, new VisualBasicHoistedLocal(index, field.Name, index));
				}
			}
			if (info.VisualBasicLocals is not VisualBasicHoistedLocal[] originalLocals)
				return indexToFields;

			// Old compilers can use the same number for several fields and not all of them have to be locals of this method. All
			// fields with that number are only used if one of them was renamed.
			var result = new Dictionary<int, List<VisualBasicHoistedLocal>>();
			foreach (var local in originalLocals)
				Add(result, local);
			foreach (var kv in indexToFields) {
				if (!result.TryGetValue(kv.Key, out var locals) || locals.Exists(a => !fieldNames.Contains(a.Name)))
					result[kv.Key] = kv.Value;
			}
			return result;
		}

		static void Add(Dictionary<int, List<VisualBasicHoistedLocal>> dict, VisualBasicHoistedLocal local) {
			if (!dict.TryGetValue(local.Index, out var locals))
				dict.Add(local.Index, locals = []);
			locals.Add(local);
		}

		const long MaxSteps = 50_000_000;

		// $VB$ResumableLocal_<name>$<index>
		public static bool TryGetIndex([NotNullWhen(true)] string? name, out int index) {
			const string prefix = "$VB$ResumableLocal_";
			index = 0;
			if (name is null || !name.StartsWith(prefix, StringComparison.Ordinal))
				return false;
			int pos = name.LastIndexOf('$') + 1;
			if (pos <= prefix.Length + 1 || pos == name.Length)
				return false;
			for (; pos < name.Length; pos++) {
				if (name[pos] is < '0' or > '9' || index > ushort.MaxValue)
					return false;
				index = index * 10 + (name[pos] - '0');
			}
			return true;
		}

		readonly struct Range {
			public readonly uint Start;
			public readonly uint End;
			public Range(uint start, uint end) {
				Start = start;
				End = end;
			}
			public bool Contains(Range other) => Start <= other.Start && other.End <= End;
			public bool IsSame(Range other) => Start == other.Start && End == other.End;
		}

		sealed class ScopeBuilder {
			readonly Dictionary<Instruction, uint> offsets;
			readonly uint bodySize;
			readonly Dictionary<PdbScope, Range> ranges = [];
			readonly HashSet<PdbScope> visited = [];

			public ScopeBuilder(Dictionary<Instruction, uint> offsets, uint bodySize) {
				this.offsets = offsets;
				this.bodySize = bodySize;
			}

			public bool TryGetRange(Instruction? start, Instruction? end, out Range range) {
				range = default;
				uint endOffset = bodySize;
				if (start is null || !offsets.TryGetValue(start, out uint startOffset) || (end is not null && !offsets.TryGetValue(end, out endOffset)))
					return false;
				range = new Range(startOffset, endOffset);
				return startOffset <= endOffset;
			}

			// The locals and constants are shared, only the scopes are new
			public bool TryClone(PdbScope scope, int depth, [NotNullWhen(true)] out PdbScope? newScope) {
				newScope = null;
				if (scope is null || depth >= WindowsPdbLimits.MaxScopeDepth || !visited.Add(scope))
					return false;
				Range range;
				// The root scope is the whole method, see WindowsPdbWriter
				if (depth == 0)
					range = new Range(0, bodySize);
				// It's an empty scope at the end of the method
				else if (scope.Start is null)
					range = new Range(bodySize, bodySize);
				else if (!TryGetRange(scope.Start, scope.End, out range))
					return false;
				newScope = new PdbScope { Start = scope.Start, End = scope.End, ImportScope = scope.ImportScope, HasNoInstructions = scope.HasNoInstructions };
				foreach (var local in scope.Variables)
					newScope.Variables.Add(local);
				foreach (var constant in scope.Constants)
					newScope.Constants.Add(constant);
				foreach (var ns in scope.Namespaces)
					newScope.Namespaces.Add(ns);
				foreach (var child in scope.Scopes) {
					if (!TryClone(child, depth + 1, out var newChild))
						return false;
					newScope.Scopes.Add(newChild);
				}
				ranges.Add(newScope, range);
				return true;
			}

			// The VB compiler never writes them to a scope that has other locals. If a scope has both, it writes two scopes with the
			// same range, and the inner one has the hoisted locals.
			PdbScope GetScopeOfHoistedLocals(PdbScope scope, Range range, ref long steps) {
				var result = scope;
				for (; ; ) {
					steps += scope.Variables.Count;
					if (!HasOtherLocals(scope))
						result = scope;
					PdbScope? next = null;
					foreach (var child in scope.Scopes) {
						steps++;
						if (ranges[child].IsSame(range)) {
							next = child;
							break;
						}
					}
					if (next is null)
						return result;
					scope = next;
				}
			}

			static bool HasOtherLocals(PdbScope scope) {
				if (scope.Constants.Count != 0)
					return true;
				foreach (var local in scope.Variables) {
					if (!TryGetIndex(local?.Name, out _))
						return true;
				}
				return false;
			}

			// Finds the scope with the range or adds it to the innermost scope that contains it
			public PdbScope GetOrCreate(PdbScope root, Instruction? start, Instruction? end, Range range, ref long steps) {
				var parent = root;
				// The Windows PDB reader returns the method as the root scope, and its only child is the compiler's top-level scope. The
				// root scope isn't written if it's empty.
				if (root.Scopes.Count == 1 && root.Variables.Count == 0 && root.Constants.Count == 0 && root.Namespaces.Count == 0 && ranges[root.Scopes[0]].IsSame(ranges[root]))
					parent = root.Scopes[0];
				for (; ; ) {
					if (ranges[parent].IsSame(range))
						return GetScopeOfHoistedLocals(parent, range, ref steps);
					PdbScope? next = null;
					foreach (var child in parent.Scopes) {
						steps++;
						if (ranges[child].Contains(range)) {
							next = child;
							break;
						}
					}
					if (next is null)
						break;
					parent = next;
				}

				var scope = new PdbScope { Start = start, End = end };
				ranges.Add(scope, range);
				var scopes = parent.Scopes;
				int index = 0;
				while (index < scopes.Count && ranges[scopes[index]].Start < range.Start)
					index++;
				int endIndex = index;
				while (endIndex < scopes.Count && range.Contains(ranges[scopes[endIndex]]))
					scope.Scopes.Add(scopes[endIndex++]);
				steps += scopes.Count;
				if (endIndex == index)
					scopes.Insert(index, scope);
				else {
					// Replace them with the new scope. RemoveAt() is only fast at the end of the list.
					scopes[index++] = scope;
					while (endIndex < scopes.Count)
						scopes[index++] = scopes[endIndex++];
					while (scopes.Count > index)
						scopes.RemoveAt(scopes.Count - 1);
				}
				return scope;
			}
		}
	}
}
