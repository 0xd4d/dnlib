// dnlib: See LICENSE.txt for more info

using System.Globalization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using dnlib.TestUtils;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.CustomAttributes {
	/// <summary>
	/// An array argument of a custom attribute starts with its number of elements. Each element uses at least one
	/// byte (the size of a primitive value is known), so a bigger number can't be read. The elements of an
	/// object[] can be arrays that again claim all the bytes that are left. The reader created a list with the
	/// claimed number of elements for each such array before it read any element, which used hundreds of times
	/// the size of the blob before an element failed to be read.
	/// </summary>
	public class CustomAttributeArrayTests {
		const byte SzArray = 0x1D, BoxedObject = 0x51, I4 = 0x08;

		readonly ModuleDefUser module = new ModuleDefUser("Test.dll");

		MemberRefUser Ctor(params TypeSig[] parameters) =>
			new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, parameters), new TypeRefUser(module, "Ns", "SomeAttribute", module));

		CustomAttribute Read(byte[] blob, ICustomAttributeType ctor) => CustomAttributeReader.Read(module, blob, ctor);

		sealed class BlobBuilder {
			readonly MemoryStream stream = new MemoryStream();
			readonly BinaryWriter writer;
			public BlobBuilder() {
				writer = new BinaryWriter(stream);
				writer.Write((ushort)1);
			}
			public long Length => stream.Length;
			public BlobBuilder Byte(byte value) { writer.Write(value); return this; }
			public BlobBuilder Int32(int value) { writer.Write(value); return this; }
			public BlobBuilder String(string value) {
				var bytes = Encoding.UTF8.GetBytes(value);
				writer.Write((byte)bytes.Length);
				writer.Write(bytes);
				return this;
			}
			public byte[] ToArray(bool namedArgumentCount = true) {
				if (namedArgumentCount)
					writer.Write((ushort)0);
				writer.Flush();
				return stream.ToArray();
			}
		}

		// Fixed: AUD-5. object o = new object[] { new object[] { new object[] { ... } } }, each array claims all bytes
		// that are left, and the innermost element is invalid.
		[Fact]
		public void NestedArraysThatClaimAllBytesAreNotAllocatedBeforeTheyAreRead() {
			const int Size = 4 * 1024 * 1024;
			var blob = new byte[Size];
			int pos = 0;
			blob[pos++] = 1;
			blob[pos++] = 0;
			for (int level = 0; level < 200 && pos + 6 < Size; level++) {
				blob[pos++] = SzArray;
				blob[pos++] = BoxedObject;
				LittleEndian.GetBytes(Size - (pos + 4)).CopyTo(blob, pos);
				pos += 4;
			}
			for (; pos < Size; pos++)
				blob[pos] = 0xEE;   // not a type
			var ctor = Ctor(module.CorLibTypes.Object);

#if NET
			long before = GC.GetAllocatedBytesForCurrentThread();
#endif
			var ca = Read(blob, ctor);
#if NET
			long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
			// The old code allocated about 460 times the size of the blob. The raw blob is copied once.
			Assert.InRange(allocated, 0, 4L * Size);
#endif

			Assert.True(ca.IsRawBlob);
			Assert.Equal(blob, ca.RawData);
		}

		// Found by mutation testing: nothing checked that an array of a primitive type isn't allocated if its elements
		// can't all be there. The list of such an array is created with its final size.
		[Theory]
		[InlineData(0x10000000)]
		[InlineData(int.MaxValue)]
		[InlineData(-2)]
		[InlineData(int.MinValue)]
		public void ArrayOfIntsWithACountThatIsTooBigIsNotAllocated(int count) {
			var blob = new BlobBuilder().Int32(count).Int32(10).Int32(20).ToArray();
			var ctor = Ctor(new SZArraySig(module.CorLibTypes.Int32));

#if NET
			long before = GC.GetAllocatedBytesForCurrentThread();
#endif
			var ca = Read(blob, ctor);
#if NET
			long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
			Assert.InRange(allocated, 0, 1024 * 1024);
#endif

			Assert.True(ca.IsRawBlob);
			Assert.Equal(blob, ca.RawData);
		}

		// An int[] with more elements than there are bytes for 4 bytes each can't be read
		[Theory]
		[InlineData(2, false)]
		[InlineData(3, true)]
		public void AnArrayCanOnlyHaveAsManyElementsAsThereAreBytesFor(int count, bool isRaw) {
			// 2 ints, without the named argument count: 8 bytes are left after the count
			var blob = new BlobBuilder().Int32(count).Int32(10).Int32(20).ToArray(namedArgumentCount: false);

			var ca = Read(blob, Ctor(new SZArraySig(module.CorLibTypes.Int32)));

			Assert.Equal(isRaw, ca.IsRawBlob);
			if (!isRaw)
				Assert.Equal(new object[] { 10, 20 }, ((IList<CAArgument>)ca.ConstructorArguments[0].Value!).Select(a => a.Value));
		}

		// Arrays bigger than the first capacity of a list of variable-size elements, and of fixed-size elements
		[Fact]
		public void BigArraysAreRead() {
			const int Count = 5000;
			var blob = new BlobBuilder();
			blob.Int32(Count);
			for (int i = 0; i < Count; i++)
				blob.Int32(i);
			blob.Int32(Count);
			for (int i = 0; i < Count; i++)
				blob.String("s" + i.ToString(CultureInfo.InvariantCulture));
			// object: new object[] { new object[] { 0 }, new object[] { 1 }, ... }
			blob.Byte(SzArray).Byte(BoxedObject).Int32(Count);
			for (int i = 0; i < Count; i++)
				blob.Byte(SzArray).Byte(BoxedObject).Int32(1).Byte(I4).Int32(i);

			var ca = Read(blob.ToArray(), Ctor(new SZArraySig(module.CorLibTypes.Int32), new SZArraySig(module.CorLibTypes.String), module.CorLibTypes.Object));

			Assert.False(ca.IsRawBlob);
			var ints = (IList<CAArgument>)ca.ConstructorArguments[0].Value!;
			Assert.Equal(Enumerable.Range(0, Count).Cast<object>(), ints.Select(a => a.Value));
			var strings = (IList<CAArgument>)ca.ConstructorArguments[1].Value!;
			Assert.Equal(Enumerable.Range(0, Count).Select(i => "s" + i.ToString(CultureInfo.InvariantCulture)), strings.Select(a => ((UTF8String)a.Value!).String));
			var outer = (IList<CAArgument>)ca.ConstructorArguments[2].Value!;
			Assert.Equal(Count, outer.Count);
			for (int i = 0; i < Count; i++) {
				var inner = (IList<CAArgument>)outer[i].Value!;
				Assert.Equal(i, Assert.Single(inner).Value);
			}
		}
	}
}
