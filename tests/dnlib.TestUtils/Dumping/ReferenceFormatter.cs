// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using dnlib.DotNet;

namespace dnlib.TestUtils.Dumping {
	/// <summary>
	/// Describes what a reference refers to: a type, a member, a signature or a scope (assembly, module, file).
	/// The text has names and signatures but no tokens, since the writer can give everything a new token.
	/// </summary>
	static class ReferenceFormatter {
		// Invalid metadata can have references that refer to themselves
		const int MaxDepth = 40;
		const string TooDeep = "<too deep>";

		public static string Format(object? reference) => Format(reference, 0);

		static string Format(object? reference, int depth) {
			if (depth > MaxDepth)
				return TooDeep;
			depth++;
			return reference switch {
				null => "null",
				TypeSig typeSig => FormatTypeSig(typeSig, depth),
				TypeDef typeDef => "typedef:" + FormatTypeDefName(typeDef),
				TypeRef typeRef => "typeref:" + DumpText.Quote(typeRef.Namespace) + "." + DumpText.Quote(typeRef.Name) + " in " + Format(typeRef.ResolutionScope, depth),
				TypeSpec typeSpec => "typespec(" + FormatTypeSig(typeSpec.TypeSig, depth) + ")",
				FieldDef field => "fielddef:" + FormatTypeDefName(field.DeclaringType) + "::" + DumpText.Quote(field.Name) + " " + Format(field.FieldSig, depth),
				MethodDef method => "methoddef:" + FormatTypeDefName(method.DeclaringType) + "::" + DumpText.Quote(method.Name) + " " + Format(method.MethodSig, depth),
				MemberRef memberRef => "memberref:" + Format(memberRef.Class, depth) + "::" + DumpText.Quote(memberRef.Name) + " " + Format(memberRef.Signature, depth),
				MethodSpec methodSpec => "methodspec:" + Format(methodSpec.Method, depth) + " " + Format(methodSpec.GenericInstMethodSig, depth),
				StandAloneSig standAloneSig => "standalonesig:" + Format(standAloneSig.Signature, depth),
				EventDef @event => "eventdef:" + FormatTypeDefName(@event.DeclaringType) + "::" + DumpText.Quote(@event.Name) + " " + Format(@event.EventType, depth),
				PropertyDef property => "propertydef:" + FormatTypeDefName(property.DeclaringType) + "::" + DumpText.Quote(property.Name) + " " + Format(property.PropertySig, depth),
				AssemblyRef assemblyRef => FormatAssemblyRef(assemblyRef),
				AssemblyDef assembly => "assembly:" + DumpText.Quote(assembly.Name),
				ModuleRef moduleRef => "moduleref:" + DumpText.Quote(moduleRef.Name),
				ModuleDef module => "module:" + DumpText.Quote(module.Name),
				ExportedType exportedType => "exportedtype:" + DumpText.Quote(exportedType.TypeNamespace) + "." + DumpText.Quote(exportedType.TypeName) + " in " + Format(exportedType.Implementation, depth),
				FileDef file => "file:" + DumpText.Quote(file.Name) + " hash=" + DumpText.Hex(file.HashValue) + " metadata=" + file.ContainsMetadata,
				MethodSig methodSig => FormatMethodSig(methodSig, depth),
				FieldSig fieldSig => "fieldsig(" + fieldSig.GetCallingConvention() + " " + FormatTypeSig(fieldSig.Type, depth) + ")",
				PropertySig propertySig => "propertysig(" + propertySig.CallingConvention + " genparams=" + propertySig.GenParamCount.ToString(CultureInfo.InvariantCulture) +
					" " + FormatTypeSig(propertySig.RetType, depth) + " (" + FormatTypeSigs(propertySig.Params, depth) + "))",
				LocalSig localSig => "localsig(" + localSig.GetCallingConvention() + " " + FormatTypeSigs(localSig.Locals, depth) + ")",
				GenericInstMethodSig genericInstMethodSig => "genericinstmethodsig(" + genericInstMethodSig.GetCallingConvention() + " <" + FormatTypeSigs(genericInstMethodSig.GenericArguments, depth) + ">)",
				_ => "unknown reference of type " + reference.GetType().Name,
			};
		}

		/// <summary>
		/// Returns the namespace and name of a type. A nested type has its declaring types first.
		/// </summary>
		public static string FormatTypeDefName(TypeDef? type) {
			if (type is null)
				return "null";
			var names = new List<string>();
			// Invalid metadata (or code that uses the API) can create a type that's nested in itself
			const int maxNestingLevels = 100;
			for (int i = 0; i < maxNestingLevels && type is not null; i++) {
				names.Add(DumpText.Quote(type.Namespace) + "." + DumpText.Quote(type.Name));
				type = type.DeclaringType;
			}
			names.Reverse();
			return string.Join("/", names);
		}

		static string FormatAssemblyRef(AssemblyRef assemblyRef) {
			// The reader returns an empty array and the API user can use null: they're written the same way
			var publicKeyOrToken = assemblyRef.PublicKeyOrToken?.Data ?? Array2.Empty;
			var hash = assemblyRef.Hash ?? Array2.Empty;
			return "assemblyref:" + DumpText.Quote(assemblyRef.Name) + " version=" + assemblyRef.Version + " culture=" + DumpText.Quote(assemblyRef.Culture) +
				" key=" + DumpText.Hex(publicKeyOrToken) + " flags=" + assemblyRef.Attributes + " hash=" + DumpText.Hex(hash);
		}

		static string FormatMethodSig(MethodSig methodSig, int depth) {
			var sb = new StringBuilder();
			sb.Append("methodsig(").Append(methodSig.CallingConvention);
			sb.Append(" genparams=").Append(methodSig.GenParamCount.ToString(CultureInfo.InvariantCulture));
			sb.Append(' ').Append(FormatTypeSig(methodSig.RetType, depth));
			sb.Append(" (").Append(FormatTypeSigs(methodSig.Params, depth)).Append(')');
			// The parameters after the "..." in the signature of a call to a vararg method
			if (methodSig.ParamsAfterSentinel is not null)
				sb.Append(" sentinel (").Append(FormatTypeSigs(methodSig.ParamsAfterSentinel, depth)).Append(')');
			sb.Append(')');
			return sb.ToString();
		}

		static string FormatTypeSigs(IList<TypeSig> typeSigs, int depth) {
			var texts = new List<string>(typeSigs.Count);
			foreach (var typeSig in typeSigs)
				texts.Add(FormatTypeSig(typeSig, depth));
			return string.Join(", ", texts);
		}

		static string FormatTypeSig(TypeSig? typeSig, int depth) {
			if (depth > MaxDepth)
				return TooDeep;
			depth++;
			return typeSig switch {
				null => "null",
				CorLibTypeSig corLibTypeSig => corLibTypeSig.ElementType + ":" + Format(corLibTypeSig.TypeDefOrRef, depth),
				ClassSig classSig => "class " + Format(classSig.TypeDefOrRef, depth),
				ValueTypeSig valueTypeSig => "valuetype " + Format(valueTypeSig.TypeDefOrRef, depth),
				GenericVar genericVar => "!" + genericVar.Number.ToString(CultureInfo.InvariantCulture),
				GenericMVar genericMVar => "!!" + genericMVar.Number.ToString(CultureInfo.InvariantCulture),
				SentinelSig => "sentinel",
				FnPtrSig fnPtrSig => "fnptr " + Format(fnPtrSig.MethodSig, depth),
				GenericInstSig genericInstSig => FormatTypeSig(genericInstSig.GenericType, depth) + "<" + FormatTypeSigs(genericInstSig.GenericArguments, depth) + ">",
				PtrSig => FormatTypeSig(typeSig.Next, depth) + "*",
				ByRefSig => FormatTypeSig(typeSig.Next, depth) + "&",
				ArraySig arraySig => FormatTypeSig(typeSig.Next, depth) + "[rank=" + arraySig.Rank.ToString(CultureInfo.InvariantCulture) +
					" sizes=" + Join(arraySig.Sizes) + " lowerbounds=" + Join(arraySig.LowerBounds) + "]",
				SZArraySig => FormatTypeSig(typeSig.Next, depth) + "[]",
				CModReqdSig modifier => FormatTypeSig(typeSig.Next, depth) + " modreq(" + Format(modifier.Modifier, depth) + ")",
				CModOptSig modifier => FormatTypeSig(typeSig.Next, depth) + " modopt(" + Format(modifier.Modifier, depth) + ")",
				PinnedSig => FormatTypeSig(typeSig.Next, depth) + " pinned",
				ValueArraySig valueArraySig => FormatTypeSig(typeSig.Next, depth) + " valuearray(" + valueArraySig.Size.ToString(CultureInfo.InvariantCulture) + ")",
				ModuleSig moduleSig => FormatTypeSig(typeSig.Next, depth) + " module(" + moduleSig.Index.ToString(CultureInfo.InvariantCulture) + ")",
				_ => "unknown type sig of type " + typeSig.GetType().Name,
			};
		}

		static string Join<T>(IList<T> values) {
			var texts = new List<string>(values.Count);
			foreach (var value in values)
				texts.Add(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
			return "(" + string.Join(",", texts) + ")";
		}

		static class Array2 {
			public static readonly byte[] Empty = [];
		}
	}
}
