// dnlib: See LICENSE.txt for more info

using System.Globalization;
using System;
using System.Text;

namespace dnlib.DotNet.Writer {
	sealed class MetadataErrorContext {
		// A struct: a source is set for every type and method (many times) when a module is written.
		// It's only used in using statements, which don't box it.
		public struct ErrorSource : IDisposable {
			MetadataErrorContext? context;
			readonly object? originalValue;

			public ErrorSource(MetadataErrorContext context, object value) {
				this.context = context;
				originalValue = context.source;
				context.source = value;
			}

			public void Dispose() {
				if (context is null)
					return;
				context.source = originalValue;
				context = null;
			}
		}

		object? source;

		public MetadataEvent Event { get; set; }

		public ErrorSource SetSource(object source) => new ErrorSource(this, source);

		public void Append(string errorLevel, ref string message, ref object?[] args) {
			int count = 1;
			var stringSource = source as string;
			var tokenSource = source as IMDTokenProvider;
			if (tokenSource is not null)
				count += 2;
			int ctxArgIndex = args.Length;

			var newMessage = new StringBuilder(message);
			var newArgs = new object?[args.Length + count];
			Array.Copy(args, 0, newArgs, 0, args.Length);

			if (newMessage.Length != 0 && newMessage[newMessage.Length - 1] != '.')
				newMessage.Append('.');
			newMessage.AppendFormat(CultureInfo.InvariantCulture, " {0} occurred after metadata event {{{1}}}", errorLevel, ctxArgIndex);
			newArgs[ctxArgIndex] = Event;

			if (tokenSource is not null) {
				string sourceType = tokenSource switch {
					TypeDef => "type",
					FieldDef => "field",
					MethodDef => "method",
					EventDef => "event",
					PropertyDef => "property",
					_ => "???"
				};
				newMessage.AppendFormat(CultureInfo.InvariantCulture, " during writing {0} '{{{1}}}' (0x{{{2}:X8}})", sourceType, ctxArgIndex + 1, ctxArgIndex + 2);
				newArgs[ctxArgIndex + 1] = tokenSource;
				newArgs[ctxArgIndex + 2] = tokenSource.MDToken.Raw;
			}
			else if (stringSource is not null) {
				newMessage.AppendFormat(CultureInfo.InvariantCulture, " during writing {0}", stringSource);
			}

			message = newMessage.Append('.').ToString();
			args = newArgs;
		}
	}
}
