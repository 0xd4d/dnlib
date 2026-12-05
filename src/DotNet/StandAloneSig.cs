// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using dnlib.DotNet.MD;
using dnlib.DotNet.Pdb;

namespace dnlib.DotNet {
	/// <summary>
	/// A high-level representation of a row in the StandAloneSig table
	/// </summary>
	public abstract class StandAloneSig : IHasCustomAttribute, IHasCustomDebugInformation, IContainsGenericParameter {
		/// <summary>
		/// The row id in its table
		/// </summary>
		protected uint rid;

		/// <inheritdoc/>
		public MDToken MDToken => new MDToken(Table.StandAloneSig, rid);

		/// <inheritdoc/>
		public uint Rid {
			get => rid;
			set => rid = value;
		}

		/// <inheritdoc/>
		public int HasCustomAttributeTag => 11;

		/// <summary>
		/// From column StandAloneSig.Signature. It's a <see cref="dnlib.DotNet.LocalSig"/>, a
		/// <see cref="dnlib.DotNet.MethodSig"/> or a <see cref="dnlib.DotNet.FieldSig"/> and it's never <c>null</c>:
		/// it's an invalid locals signature (see <see cref="CallingConventionSig.IsInvalid"/>) if it couldn't be
		/// read, if the metadata has another kind of signature or if it was set to <c>null</c>. Most of these
		/// signatures are the locals of a method, so one without a valid signature is a locals signature
		/// without locals.
		/// </summary>
		/// <exception cref="ArgumentException">It's set to a signature that isn't a locals, a method or a field signature</exception>
		[AllowNull]
		public CallingConventionSig Signature {
			get => signature ?? InitializeInvalidSignature();
			set {
				if (value is not null && GetValidSignature(value) is null)
					throw new ArgumentException("The signature of a StandAloneSig must be a LocalSig, a MethodSig or a FieldSig", nameof(value));
				signature = value;
			}
		}

		CallingConventionSig InitializeInvalidSignature() {
			// Don't read the field again: another thread could've written null to it
			var tmp = dnlib.DotNet.LocalSig.CreateInvalid();
			return Interlocked.CompareExchange(ref signature, tmp, null) ?? tmp;
		}

		/// <summary>
		/// Returns <paramref name="sig"/> if it's a locals, a method or a field signature, else <c>null</c>
		/// </summary>
		/// <param name="sig">A signature or <c>null</c></param>
		internal static CallingConventionSig? GetValidSignature(CallingConventionSig? sig) =>
			sig is dnlib.DotNet.LocalSig || sig is dnlib.DotNet.MethodSig || sig is dnlib.DotNet.FieldSig ? sig : null;

		/// <summary>The signature (a locals, a method or a field signature) or <c>null</c> if there's no valid signature: the property then creates an invalid locals signature</summary>
		protected CallingConventionSig? signature;

		/// <summary>
		/// Gets all custom attributes
		/// </summary>
		public CustomAttributeCollection CustomAttributes {
			get {
				if (customAttributes is null)
					InitializeCustomAttributes();
				return customAttributes;
			}
		}
		/// <summary/>
		protected CustomAttributeCollection? customAttributes;
		/// <summary>Initializes <see cref="customAttributes"/></summary>
		[MemberNotNull(nameof(customAttributes))]
		protected virtual void InitializeCustomAttributes() =>
			Interlocked.CompareExchange(ref customAttributes, new CustomAttributeCollection(), null);

		/// <inheritdoc/>
		public bool HasCustomAttributes => CustomAttributes.Count > 0;

		/// <inheritdoc/>
		public int HasCustomDebugInformationTag => 11;

		/// <inheritdoc/>
		public bool HasCustomDebugInfos => CustomDebugInfos.Count > 0;

		/// <summary>
		/// Gets all custom debug infos
		/// </summary>
		public IList<PdbCustomDebugInfo> CustomDebugInfos {
			get {
				if (customDebugInfos is null)
					InitializeCustomDebugInfos();
				return customDebugInfos;
			}
		}
		/// <summary/>
		protected IList<PdbCustomDebugInfo>? customDebugInfos;
		/// <summary>Initializes <see cref="customDebugInfos"/></summary>
		[MemberNotNull(nameof(customDebugInfos))]
		protected virtual void InitializeCustomDebugInfos() =>
			Interlocked.CompareExchange(ref customDebugInfos, new List<PdbCustomDebugInfo>(), null);

		/// <summary>
		/// Gets/sets the method sig
		/// </summary>
		public MethodSig? MethodSig {
			get => Signature as MethodSig;
			set {
				// Setting it to null only removes the signature if it's this kind of signature
				if (value is not null || signature is MethodSig)
					signature = value;
			}
		}

		/// <summary>
		/// Gets/sets the locals sig
		/// </summary>
		public LocalSig? LocalSig {
			get => Signature as LocalSig;
			set {
				// Setting it to null only removes the signature if it's this kind of signature
				if (value is not null || signature is LocalSig)
					signature = value;
			}
		}

		/// <inheritdoc/>
		public bool ContainsGenericParameter => TypeHelper.ContainsGenericParameter(this);
	}

	/// <summary>
	/// A StandAloneSig row created by the user and not present in the original .NET file
	/// </summary>
	public class StandAloneSigUser : StandAloneSig {
		/// <summary>
		/// Default constructor
		/// </summary>
		public StandAloneSigUser() {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="localSig">A locals sig</param>
		public StandAloneSigUser(LocalSig? localSig) => signature = localSig;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="methodSig">A method sig</param>
		public StandAloneSigUser(MethodSig? methodSig) => signature = methodSig;
	}

	/// <summary>
	/// Created from a row in the StandAloneSig table
	/// </summary>
	sealed class StandAloneSigMD : StandAloneSig, IMDTokenProviderMD, IContainsGenericParameter2 {
		/// <summary>The module where this instance is located</summary>
		readonly ModuleDefMD readerModule;

		readonly uint origRid;
		readonly GenericParamContext gpContext;

		/// <inheritdoc/>
		public uint OrigRid => origRid;

		/// <summary>
		/// Gets the module where this instance is located
		/// </summary>
		internal ModuleDefMD ReaderModule => readerModule;

		/// <inheritdoc/>
		protected override void InitializeCustomAttributes() {
			// Attributes belong to the metadata row, not to its generic parameter context.
			var tmp = readerModule.GetSharedCustomAttributes(Table.StandAloneSig, origRid);
			Interlocked.CompareExchange(ref customAttributes, tmp, null);
		}

		/// <inheritdoc/>
		protected override void InitializeCustomDebugInfos() {
			// Custom debug infos belong to the metadata row, not to its generic parameter context.
			var list = readerModule.GetSharedCustomDebugInfos(Table.StandAloneSig, origRid);
			Interlocked.CompareExchange(ref customDebugInfos, list, null);
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="readerModule">The module which contains this <c>StandAloneSig</c> row</param>
		/// <param name="rid">Row ID</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <exception cref="ArgumentNullException">If <paramref name="readerModule"/> is <c>null</c></exception>
		/// <exception cref="ArgumentException">If <paramref name="rid"/> is invalid</exception>
		public StandAloneSigMD(ModuleDefMD readerModule, uint rid, GenericParamContext gpContext) {
#if DEBUG
			if (readerModule is null)
				throw new ArgumentNullException("readerModule");
			if (readerModule.TablesStream.StandAloneSigTable.IsInvalidRID(rid))
				throw new BadImageFormatException($"StandAloneSig rid {rid} does not exist");
#endif
			origRid = rid;
			this.rid = rid;
			this.readerModule = readerModule;
			this.gpContext = gpContext;
			bool b = readerModule.TablesStream.TryReadStandAloneSigRow(origRid, out var row);
			Debug2.Assert(b);
			// null if it can't be read or if it's another kind of signature: it's then an invalid locals signature
			signature = GetValidSignature(readerModule.ReadSignature(row.Signature, gpContext));
		}

		/// <summary>
		/// Reads the signature as a <c>calli</c> signature
		/// </summary>
		/// <param name="gpContext">Generic parameter context</param>
		internal MethodSig? ReadCalliSig(GenericParamContext gpContext) {
			if (!readerModule.TablesStream.TryReadStandAloneSigRow(origRid, out var row))
				return null;
			return SignatureReader.ReadCalliSig(readerModule, row.Signature, gpContext);
		}
	}
}
