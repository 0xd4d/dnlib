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
	/// A high-level representation of a row in the DeclSecurity table
	/// </summary>
	[DebuggerDisplay("{Action} Count={SecurityAttributes.Count}")]
	public abstract class DeclSecurity : IHasCustomAttribute, IHasCustomDebugInformation {
		/// <summary>
		/// The row id in its table
		/// </summary>
		protected uint rid;

		/// <inheritdoc/>
		public MDToken MDToken => new(Table.DeclSecurity, rid);

		/// <inheritdoc/>
		public uint Rid {
			get => rid;
			set => rid = value;
		}

		/// <inheritdoc/>
		public int HasCustomAttributeTag => 8;

		/// <summary>
		/// From column DeclSecurity.Action
		/// </summary>
		public SecurityAction Action {
			get => action;
			set => action = value;
		}
		/// <summary/>
		protected SecurityAction action;

		/// <summary>
		/// From column DeclSecurity.PermissionSet
		/// </summary>
		public IList<SecurityAttribute> SecurityAttributes {
			get {
				if (securityAttributes is null)
					InitializeSecurityAttributes();
				return securityAttributes;
			}
		}
		/// <summary/>
		protected IList<SecurityAttribute>? securityAttributes;
		/// <summary>Initializes <see cref="securityAttributes"/></summary>
		[MemberNotNull(nameof(securityAttributes))]
		protected virtual void InitializeSecurityAttributes() =>
			Interlocked.CompareExchange(ref securityAttributes, [], null);

		/// <summary>
		/// <c>true</c> if the blob couldn't be read (invalid metadata). <see cref="SecurityAttributes"/> is empty and the
		/// writer writes <see cref="RawData"/>.
		/// </summary>
		[MemberNotNullWhen(true, nameof(RawData))]
		public bool IsRawBlob => RawData is not null;

		/// <summary>
		/// Gets the original blob if it couldn't be read (invalid metadata), else <c>null</c>. The writer writes it
		/// instead of <see cref="SecurityAttributes"/>.
		/// </summary>
		public byte[]? RawData {
			get {
				// A full fence, so rawData isn't read before securityAttributes: rawData is set before
				// securityAttributes is set.
				if (Interlocked.CompareExchange(ref securityAttributes, null, null) is null)
					InitializeSecurityAttributes();
				return rawData;
			}
		}
		/// <summary>Set by <see cref="InitializeSecurityAttributes"/> before it sets <see cref="securityAttributes"/></summary>
		protected byte[]? rawData;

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
			Interlocked.CompareExchange(ref customAttributes, [], null);

		/// <inheritdoc/>
		public bool HasCustomAttributes => customAttributes is CustomAttributeCollection cas ? cas.Count > 0 : HasCustomAttributes_NoCollection();

		// Called if the collection hasn't been created yet. A class that knows the answer without it
		// doesn't create it: most rows of a file have no custom attributes, and a collection for every
		// one of them that is only asked this question is a lot of memory.
		private protected virtual bool HasCustomAttributes_NoCollection() => CustomAttributes.Count > 0;

		/// <inheritdoc/>
		public int HasCustomDebugInformationTag => 8;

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
			Interlocked.CompareExchange(ref customDebugInfos, [], null);

		/// <summary>
		/// <c>true</c> if <see cref="SecurityAttributes"/> is not empty
		/// </summary>
		public bool HasSecurityAttributes => SecurityAttributes.Count > 0;

		/// <summary>
		/// Gets the blob data or <c>null</c> if there's none
		/// </summary>
		/// <returns>Blob data or <c>null</c></returns>
		public abstract byte[]? GetBlob();

		/// <summary>
		/// Returns the .NET Framework 1.x XML string or null if it's not a .NET Framework 1.x format. It's only that format if
		/// it was read from a blob with that format or if the attribute was created by
		/// <see cref="SecurityAttribute.CreateFromXml(ModuleDef, string)"/>.
		/// </summary>
		/// <returns></returns>
		public string? GetNet1xXmlString() => GetNet1xXmlStringInternal(SecurityAttributes);

		internal static string? GetNet1xXmlStringInternal(IList<SecurityAttribute>? secAttrs, bool isNet1xXmlIfUnknown = false) {
			if (secAttrs is null || secAttrs.Count != 1)
				return null;
			var sa = secAttrs[0];
			// The .NET Framework 2.0 format can have the same attribute: [PermissionSet(SecurityAction.Demand, XML = "...")]
			if (sa is null || !(sa.IsNet1xXml ?? isNet1xXmlIfUnknown))
				return null;
			// The user could've changed it to an attribute that isn't XML text
			if (sa.TypeFullName != "System.Security.Permissions.PermissionSetAttribute")
				return null;
			if (sa.NamedArguments.Count != 1)
				return null;
			var na = sa.NamedArguments[0];
			if (na is null || !na.IsProperty || na.Name != "XML")
				return null;
			if (na.Type.GetElementType() != ElementType.String)
				return null;
			var arg = na.Argument;
			if (arg.Type.GetElementType() != ElementType.String)
				return null;
			var utf8 = arg.Value as UTF8String;
			if (utf8 is not null)
				return utf8;
			if (arg.Value is string s)
				return s;
			return null;
		}
	}

	/// <summary>
	/// A DeclSecurity row created by the user and not present in the original .NET file
	/// </summary>
	public class DeclSecurityUser : DeclSecurity {
		/// <summary>
		/// Default constructor
		/// </summary>
		public DeclSecurityUser() {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="action">The security action</param>
		/// <param name="securityAttrs">The security attributes (now owned by this)</param>
		public DeclSecurityUser(SecurityAction action, IList<SecurityAttribute>? securityAttrs) {
			this.action = action;
			securityAttributes = securityAttrs;
		}

		/// <inheritdoc/>
		public override byte[]? GetBlob() => null;
	}

	/// <summary>
	/// Created from a row in the DeclSecurity table
	/// </summary>
	sealed class DeclSecurityMD : DeclSecurity, IMDTokenProviderMD {
		/// <summary>The module where this instance is located</summary>
		readonly ModuleDefMD readerModule;
		readonly uint permissionSet;

		/// <inheritdoc/>
		public uint OrigRid { get; }

		/// <inheritdoc/>
		protected override void InitializeSecurityAttributes() {
			var gpContext = new GenericParamContext();
			var tmp = DeclSecurityReader.TryRead(readerModule, readerModule.BlobStream.CreateReader(permissionSet), gpContext, isOriginalData: true);
			if (tmp is null) {
				// Keep the blob so it can be written again
				rawData = GetBlob();
				tmp = [];
			}
			Interlocked.CompareExchange(ref securityAttributes, tmp, null);
		}

		private protected override bool HasCustomAttributes_NoCollection() {
			// The collection is created if it won't be empty: the rows are only searched for once
			var tmp = readerModule.TryCreateCustomAttributeCollection(Table.DeclSecurity, OrigRid);
			if (tmp is null)
				return false;
			return (Interlocked.CompareExchange(ref customAttributes, tmp, null) ?? tmp).Count > 0;
		}

		/// <inheritdoc/>
		protected override void InitializeCustomAttributes() {
			var tmp = readerModule.CreateCustomAttributeCollection(Table.DeclSecurity, OrigRid);
			Interlocked.CompareExchange(ref customAttributes, tmp, null);
		}

		/// <inheritdoc/>
		protected override void InitializeCustomDebugInfos() {
			var list = new List<PdbCustomDebugInfo>();
			var gpContext = new GenericParamContext();
			readerModule.InitializeCustomDebugInfos(new MDToken(MDToken.Table, OrigRid), gpContext, list);
			Interlocked.CompareExchange(ref customDebugInfos, list, null);
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="readerModule">The module which contains this <c>DeclSecurity</c> row</param>
		/// <param name="rid">Row ID</param>
		public DeclSecurityMD(ModuleDefMD readerModule, uint rid) {
			OrigRid = rid;
			this.rid = rid;
			this.readerModule = readerModule;
			bool b = readerModule.TablesStream.TryReadDeclSecurityRow(OrigRid, out var row);
			Debug2.Assert(b);
			permissionSet = row.PermissionSet;
			action = (SecurityAction)row.Action;
		}

		/// <inheritdoc/>
		public override byte[]? GetBlob() => readerModule.BlobStream.Read(permissionSet);
	}
}
