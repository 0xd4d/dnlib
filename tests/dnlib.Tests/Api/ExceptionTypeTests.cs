// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Api {
	/// <summary>
	/// dnlib's public exception types have the usual constructors: no arguments, a message, a message and an inner
	/// exception. They don't have a serialization constructor.
	/// </summary>
	public class ExceptionTypeTests {
		public static TheoryData<string> ExceptionTypes {
			get {
				var data = new TheoryData<string>();
				foreach (var type in GetExceptionTypes())
					data.Add(type.FullName!);
				return data;
			}
		}

		static IEnumerable<Type> GetExceptionTypes() =>
			typeof(ModuleDef).Assembly.GetExportedTypes().Where(a => typeof(Exception).IsAssignableFrom(a) && !a.IsAbstract).OrderBy(a => a.FullName, StringComparer.Ordinal);

		static Type GetType(string fullName) => typeof(ModuleDef).Assembly.GetType(fullName, throwOnError: true)!;

		[Fact]
		public void TheKnownExceptionTypesAreFound() {
			var names = GetExceptionTypes().Select(a => a.Name).ToArray();

			Assert.Contains(nameof(ResolveException), names);
			Assert.Contains(nameof(AssemblyResolveException), names);
			Assert.Contains(nameof(InvalidMetadataException), names);
			Assert.Contains(nameof(dnlib.DotNet.Emit.InvalidMethodException), names);
			Assert.Contains(nameof(dnlib.DotNet.Writer.ModuleWriterException), names);
		}

		[Theory, MemberData(nameof(ExceptionTypes))]
		public void TheConstructorWithoutArgumentsHasADefaultMessage(string fullName) {
			var ctor = GetType(fullName).GetConstructor(Type.EmptyTypes);
			if (ctor is null)
				return;

			var exception = (Exception)ctor.Invoke(null);

			Assert.False(string.IsNullOrEmpty(exception.Message));
			Assert.Null(exception.InnerException);
		}

		[Theory, MemberData(nameof(ExceptionTypes))]
		public void TheMessageIsStored(string fullName) {
			var ctor = GetType(fullName).GetConstructor(new[] { typeof(string) });
			if (ctor is null)
				return;

			var exception = (Exception)ctor.Invoke(new object[] { "the message" });

			Assert.Equal("the message", exception.Message);
		}

		[Theory, MemberData(nameof(ExceptionTypes))]
		public void TheMessageAndTheInnerExceptionAreStored(string fullName) {
			var ctor = GetType(fullName).GetConstructor(new[] { typeof(string), typeof(Exception) });
			if (ctor is null)
				return;
			var inner = new InvalidOperationException("inner");

			var exception = (Exception)ctor.Invoke(new object[] { "the message", inner });

			Assert.Equal("the message", exception.Message);
			Assert.Same(inner, exception.InnerException);
		}

		// Formatter-based serialization is obsolete (.NET no longer has BinaryFormatter), dnlib's exceptions don't
		// support it.
		[Theory, MemberData(nameof(ExceptionTypes))]
		public void ThereIsNoSerializationConstructor(string fullName) {
			var type = GetType(fullName);
			var serializationCtor = type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
				new[] { typeof(SerializationInfo), typeof(StreamingContext) }, null);

			Assert.Null(serializationCtor);
#pragma warning disable SYSLIB0050 // TypeAttributes.Serializable is obsolete
			Assert.Equal(0, (int)(type.Attributes & System.Reflection.TypeAttributes.Serializable));
#pragma warning restore SYSLIB0050
		}
	}
}
