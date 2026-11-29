// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Text;
using dnlib.DotNet;
using dnlib.IO;
using Xunit;

namespace dnlib.Tests.IO {
	/// <summary>
	/// The arguments that the public APIs of <see cref="DataReader"/>, <see cref="DataReaderFactory"/>,
	/// <see cref="DataStreamFactory"/> and the stream of <see cref="DataReader.AsStream"/> reject, and what these
	/// APIs do with empty data.
	/// </summary>
	public unsafe class DataReaderArgumentTests {
		static DataReaderFactory CreateFactory() => ByteArrayDataReaderFactory.Create(new byte[] { 1, 2, 3, 4 }, null);

		// The overloads with an int offset or length reject negative values and read what the uint overload reads
		[Fact]
		public void CreateReaderRejectsANegativeOffsetOrLength() {
			var factory = CreateFactory();

			Assert.Throws<ArgumentOutOfRangeException>(() => factory.CreateReader(0U, -1));
			Assert.Throws<ArgumentOutOfRangeException>(() => factory.CreateReader(-1, 1U));
			Assert.Equal("offset", Assert.Throws<ArgumentOutOfRangeException>(() => factory.CreateReader(-1, 1)).ParamName);
			Assert.Equal("length", Assert.Throws<ArgumentOutOfRangeException>(() => factory.CreateReader(1, -1)).ParamName);

			Assert.Equal(new byte[] { 2, 3 }, factory.CreateReader(1U, 2).ToArray());
			Assert.Equal(new byte[] { 2, 3 }, factory.CreateReader(1, 2U).ToArray());
			Assert.Equal(new byte[] { 2, 3 }, factory.CreateReader(1, 2).ToArray());
		}

		// The factories and data streams need data, a null array or pointer is rejected
		[Fact]
		public void FactoriesAndStreamsNeedData() {
			Assert.Throws<ArgumentNullException>(() => ByteArrayDataReaderFactory.Create(null!, null));
			Assert.Throws<ArgumentNullException>(() => NativeMemoryDataReaderFactory.Create(null, 1, null));
			Assert.Throws<ArgumentNullException>(() => DataStreamFactory.Create((byte[])null!));
			Assert.Throws<ArgumentNullException>(() => DataStreamFactory.Create((byte*)null));
		}

		// The methods that read strings need an encoding
		[Fact]
		public void StringMethodsNeedAnEncoding() {
			var reader = CreateFactory().CreateReader();
			Assert.Throws<ArgumentNullException>(() => reader.ReadSerializedString(null!));
			Assert.Throws<ArgumentNullException>(() => reader.TryReadZeroTerminatedString(null!));
		}

		// Reading no bytes into a pointer does nothing, also without a pointer. A negative length is an error.
		[Fact]
		public void ReadingBytesIntoAPointerChecksTheLength() {
			var reader = CreateFactory().CreateReader();
			reader.ReadBytes(null, 0);
			Assert.Equal(0U, reader.Position);
			var buffer = new byte[4];
			fixed (byte* p = buffer) {
				var p2 = p;
				Assert.Throws<DataReaderException>(() => reader.ReadBytes(p2, -1));
				reader.ReadBytes(p2, 2);
			}
			Assert.Equal(new byte[] { 1, 2, 0, 0 }, buffer);
		}

		// An empty reader has no string that ends with a zero
		[Fact]
		public void AnEmptyReaderHasNoZeroTerminatedString() {
			var reader = default(DataReader);
			Assert.Null(reader.TryReadZeroTerminatedString(Encoding.Unicode));
		}

		// The stream of a reader can only be read
		[Fact]
		public void TheStreamOfAReaderCanOnlyBeRead() {
			var stream = CreateFactory().CreateReader().AsStream();

			Assert.Throws<ArgumentNullException>(() => stream.Read(null!, 0, 1));
			Assert.Throws<ArgumentOutOfRangeException>(() => stream.Read(new byte[1], -1, 1));
			Assert.Throws<ArgumentOutOfRangeException>(() => stream.Read(new byte[1], 0, -1));
			Assert.Throws<NotSupportedException>(() => stream.SetLength(1));
			Assert.Throws<NotSupportedException>(() => stream.Write(new byte[1], 0, 1));
			stream.Flush();
			var buffer = new byte[4];
			Assert.Equal(4, stream.Read(buffer, 0, 4));
			Assert.Equal(new byte[] { 1, 2, 3, 4 }, buffer);
		}

		// A stream that has fewer bytes than its length says can't be loaded
		[Fact]
		public void AStreamThatEndsTooEarlyCanNotBeLoaded() =>
			Assert.Throws<IOException>(() => ModuleDefMD.Load(new TooShortStream()));

		sealed class TooShortStream : MemoryStream {
			public TooShortStream() : base(new byte[10]) { }
			public override long Length => 100;
		}
	}
}
