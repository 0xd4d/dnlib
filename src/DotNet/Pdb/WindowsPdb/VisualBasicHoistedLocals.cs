// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using dnlib.DotNet.Emit;

namespace dnlib.DotNet.Pdb.WindowsPdb {
	/// <summary>
	/// The locals of a VB iterator or async method are fields of its state machine type. A portable PDB has the scopes of
	/// these fields (<see cref="PdbStateMachineHoistedLocalScopesCustomDebugInfo"/>). In a Windows PDB they're locals of the
	/// MoveNext method with the field's name, eg. <c>$VB$ResumableLocal_name$0</c>, in a scope with the same code.
	/// C# uses the same custom debug info in both kinds of PDBs.
	/// </summary>
	sealed class VisualBasicHoistedLocals {
		// The index and name of the locals in each scope
		readonly Dictionary<PdbScope, List<KeyValuePair<int, string>>> scopeToLocals = [];

		public bool TryGetLocals(PdbScope scope, [NotNullWhen(true)] out List<KeyValuePair<int, string>>? locals) =>
			scopeToLocals.TryGetValue(scope, out locals);

		/// <summary>
		/// Returns <c>null</c> if it's not a MoveNext method with hoisted locals
		/// </summary>
		/// <param name="method">Method</param>
		/// <param name="body">Its body</param>
		/// <param name="rootScope">The root scope. It's replaced with a new root scope that also has the hoisted locals' scopes.
		/// The user's scopes aren't changed.</param>
		/// <param name="steps">Number of scopes that were checked in all methods</param>
		/// <param name="error">Called if there's an error</param>
		/// <param name="warning">Called if the scope of a local is invalid</param>
		public static VisualBasicHoistedLocals? Create(MethodDef method, CilBody body, ref PdbScope rootScope, ref long steps, Action<string, object?[]> error, Action<string, object?[]> warning) {
			PdbStateMachineHoistedLocalScopesCustomDebugInfo? info = null;
			foreach (var cdi in method.CustomDebugInfos)
				info ??= cdi as PdbStateMachineHoistedLocalScopesCustomDebugInfo;
			if (info is null || method.DeclaringType is not TypeDef stateMachineType)
				return null;

			var names = new Dictionary<int, string>();
			foreach (var field in stateMachineType.Fields) {
				if (field is not null && TryGetIndex(field.Name, out int index))
					names[index] = field.Name;
			}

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
			for (int i = 0; i < info.Scopes.Count; i++) {
				var hoistedScope = info.Scopes[i];
				if (hoistedScope.IsSynthesizedLocal || !names.TryGetValue(i, out var name))
					continue;
				if (!builder.TryGetRange(hoistedScope.Start, hoistedScope.End, out var range)) {
					warning("The scope of hoisted local {0} is invalid, maybe an instruction was removed from the body. The local isn't written. Method {1} ({2:X8})", [name, method, method.MDToken.Raw]);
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
				locals.Add(new KeyValuePair<int, string>(i, name));
			}
			rootScope = newRoot;
			return result;
		}

		const long MaxSteps = 50_000_000;

		// $VB$ResumableLocal_<name>$<index>
		static bool TryGetIndex(string name, out int index) {
			const string prefix = "$VB$ResumableLocal_";
			index = 0;
			if (!name.StartsWith(prefix, StringComparison.Ordinal))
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
				if (scope is null || depth >= WindowsPdbWriter.MaxScopeDepth || !visited.Add(scope))
					return false;
				Range range;
				// The root scope is the whole method, see WindowsPdbWriter
				if (depth == 0)
					range = new Range(0, bodySize);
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

			// Finds the scope with the range or adds it to the innermost scope that contains it
			public PdbScope GetOrCreate(PdbScope root, Instruction? start, Instruction? end, Range range, ref long steps) {
				var parent = root;
				for (; ; ) {
					if (ranges[parent].IsSame(range))
						return parent;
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
