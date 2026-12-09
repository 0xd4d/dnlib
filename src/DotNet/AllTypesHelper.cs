// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;

namespace dnlib.DotNet {
	/// <summary>
	/// Returns types and all their nested types
	/// </summary>
	readonly struct AllTypesHelper {
		struct Frame {
			public IList<TypeDef> List;
			// Types: the next index. TypesReverse: the number of types left (from the end).
			public int Index;
			public int Count;
			// The type whose nested types are in List, or null for the root list
			public TypeDef? Owner;
		}

		// A type is in at most one list (the reader gives each type one enclosing type and a type can't be
		// added to two lists), so the only problem is a cycle (eg. a nested type that's its own declaring
		// type, which a corrupt file can have), which isn't reachable from a module's types. A cycle makes
		// the stack grow forever, so the types on the stack are only checked if it's deeper than this. Then
		// the owners on the stack are also in a set, else a long chain of nested types takes O(n^2) time.
		const int MaxDepthWithoutCycleCheck = 64;

		/// <summary>
		/// Returns every type in <paramref name="types"/> and all their nested types. A type is returned
		/// before its nested types. Types added to a list during the enumeration might not be returned, and
		/// removing types throws.
		/// </summary>
		/// <param name="types">Types</param>
		public static IEnumerable<TypeDef> Types(IList<TypeDef> types) {
			var stack = new Frame[8];
			int depth = 0;
			HashSet<TypeDef>? owners = null;
			stack[depth++] = new Frame { List = types, Index = 0, Count = types.Count };
			while (depth > 0) {
				int top = depth - 1;
				int index = stack[top].Index;
				if (index >= stack[top].Count) {
					if (owners is not null && stack[top].Owner is TypeDef owner)
						owners.Remove(owner);
					stack[top] = default;
					depth--;
					continue;
				}
				stack[top].Index = index + 1;
				var type = stack[top].List[index];
				if (type is null)
					continue;
				var nestedTypes = type.NestedTypes;
				int count = nestedTypes.Count;
				if (count == 0) {
					yield return type;
					continue;
				}
				if (depth > MaxDepthWithoutCycleCheck && IsOnStack(stack, depth, ref owners, type))
					continue;
				yield return type;
				Push(ref stack, ref depth, owners, new Frame { List = nestedTypes, Index = 0, Count = count, Owner = type });
			}
		}

		/// <summary>
		/// Returns the same types as <see cref="Types(IList{TypeDef})"/> in reverse order: each list
		/// from its end, and a type after its nested types (also in reverse order).
		/// </summary>
		/// <param name="types">Types</param>
		public static IEnumerable<TypeDef> TypesReverse(IList<TypeDef> types) {
			var stack = new Frame[8];
			int depth = 0;
			HashSet<TypeDef>? owners = null;
			stack[depth++] = new Frame { List = types, Index = types.Count };
			while (depth > 0) {
				int top = depth - 1;
				int left = stack[top].Index;
				if (left == 0) {
					var owner = stack[top].Owner;
					stack[top] = default;
					depth--;
					if (owner is not null) {
						owners?.Remove(owner);
						yield return owner;
					}
					continue;
				}
				left--;
				stack[top].Index = left;
				var type = stack[top].List[left];
				if (type is null)
					continue;
				var nestedTypes = type.NestedTypes;
				int count = nestedTypes.Count;
				if (count == 0) {
					yield return type;
					continue;
				}
				if (depth > MaxDepthWithoutCycleCheck && IsOnStack(stack, depth, ref owners, type))
					continue;
				Push(ref stack, ref depth, owners, new Frame { List = nestedTypes, Index = count, Owner = type });
			}
		}

		static void Push(ref Frame[] stack, ref int depth, HashSet<TypeDef>? owners, Frame frame) {
			if (depth == stack.Length) {
				var newStack = new Frame[stack.Length * 2];
				System.Array.Copy(stack, newStack, depth);
				stack = newStack;
			}
			stack[depth++] = frame;
			if (owners is not null && frame.Owner is not null)
				owners.Add(frame.Owner);
		}

		// Creates the set of owners the first time the stack is deep enough to check for a cycle
		static bool IsOnStack(Frame[] stack, int depth, ref HashSet<TypeDef>? owners, TypeDef type) {
			if (owners is null) {
				owners = new HashSet<TypeDef>();
				for (int i = 0; i < depth; i++) {
					if (stack[i].Owner is TypeDef owner)
						owners.Add(owner);
				}
			}
			return owners.Contains(type);
		}
	}
}
