// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using dnlib.DotNet.MD;
using dnlib.PE;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// Finds native data of a module that <see cref="ModuleWriter"/> can't write. It creates a new file: it only writes the
	/// vtable slots of exported methods, and the data of each field is copied to a new location.
	/// </summary>
	static class LostNativeData {
		const int RelocDirectoryIndex = 5;

		readonly struct Range {
			public readonly uint Start;
			public readonly ulong End;
			public Range(uint start, int length) {
				Start = start;
				End = (ulong)start + (uint)length;
			}
		}

		/// <summary>
		/// Checks whether there's a method with native code that's in the original file
		/// </summary>
		public static bool HasNativeBodies(ModuleDef module, Metadata metadata) {
			foreach (var kv in metadata.methodToNativeBody) {
				// There's another warning if it's another module's method
				if (kv.Key is MethodDefMD method && method.ReaderModule == module && Metadata.IsOriginalNativeBody(method, kv.Value))
					return true;
			}
			return false;
		}

		/// <summary>
		/// Checks whether there's a vtable slot whose method isn't exported: nothing refers to the slot of the new file
		/// </summary>
		public static bool HasVTableSlotsOfMethodsThatAreNotExported(ModuleDef module) {
			if (module.VTableFixups is not VTableFixups vtableFixups)
				return false;
			foreach (var vtable in vtableFixups) {
				// The metadata writer reports it
				if (vtable is null)
					continue;
				foreach (var method in vtable) {
					if (method is null)
						continue;
					// Methods that were removed from the module aren't lost
					if (method is not MethodDef methodDef || (methodDef.Module == module && methodDef.ExportInfo is null))
						return true;
				}
			}
			return false;
		}

		/// <summary>
		/// Checks whether the data of some field has an address (a base relocation). The address isn't updated.
		/// </summary>
		public static bool HasFieldDataWithAddresses(ModuleDefMD module, Metadata metadata) {
			// The CLR doesn't relocate an IL-only file
			if ((module.Metadata.ImageCor20Header.Flags & ComImageFlags.ILOnly) != 0)
				return false;
			var peImage = module.Metadata.PEImage;
			var directory = peImage.ImageNTHeaders.OptionalHeader.DataDirectories[RelocDirectoryIndex];
			if (directory.VirtualAddress == 0 || directory.Size == 0 || !PEImage.CanRead(peImage, directory.VirtualAddress, directory.Size))
				return false;

			var ranges = new List<Range>();
			foreach (var kv in metadata.FieldInitialValues) {
				uint rva = GetOrigDataRva(module, kv.Key);
				var data = kv.Value.Data;
				// It has no addresses of the original file if the user replaced the data
				if (rva != 0 && data.Length != 0 && Utils.Equals(data, module.ReadDataAt((RVA)rva, data.Length)))
					ranges.Add(new Range(rva, data.Length));
			}
			if (ranges.Count == 0)
				return false;
			ranges.Sort((a, b) => a.Start.CompareTo(b.Start));
			// Fields can overlap, and the ends must be sorted too
			int count = 1;
			for (int i = 1; i < ranges.Count; i++) {
				if (ranges[i].End > ranges[count - 1].End)
					ranges[count++] = ranges[i];
			}

			foreach (var relocation in BaseRelocation.Read(peImage)) {
				if (Contains(ranges, count, relocation.Rva))
					return true;
			}
			return false;
		}

		static bool Contains(List<Range> ranges, int count, ulong rva) {
			int lo = 0, hi = count - 1;
			while (lo <= hi) {
				int mid = lo + (hi - lo) / 2;
				if (ranges[mid].End <= rva)
					lo = mid + 1;
				else if (ranges[mid].Start > rva)
					hi = mid - 1;
				else
					return true;
			}
			return false;
		}

		/// <summary>
		/// Checks whether two fields use the same writable data. Each field gets its own copy, so a value that's stored in
		/// one field isn't read from the other field.
		/// </summary>
		public static bool HasSharedWritableFieldData(ModuleDefMD module, Metadata metadata) {
			// There are only a few such fields, if any
			if (metadata.WritableConstants.IsEmpty && metadata.ThreadLocalConstants.IsEmpty)
				return false;
			var ranges = new List<Range>();
			foreach (var kv in metadata.FieldInitialValues) {
				uint rva = GetOrigDataRva(module, kv.Key);
				if (rva != 0 && kv.Value.Data.Length != 0 && ((FieldDefMD)kv.Key).IsOrigDataWritable)
					ranges.Add(new Range(rva, kv.Value.Data.Length));
			}
			ranges.Sort((a, b) => a.Start.CompareTo(b.Start));
			// If any two overlap, two neighbors do too
			for (int i = 1; i < ranges.Count; i++) {
				if (ranges[i].Start < ranges[i - 1].End)
					return true;
			}
			return false;
		}

		static uint GetOrigDataRva(ModuleDefMD module, FieldDef field) =>
			field is FieldDefMD fieldMD && fieldMD.ReaderModule == module ? fieldMD.OrigDataRva : 0;
	}
}
