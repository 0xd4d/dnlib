// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using dnlib.DotNet.MD;
using dnlib.DotNet.Pdb;
using dnlib.Threading;

namespace dnlib.DotNet {
	/// <summary>
	/// A high-level representation of a row in the Event table
	/// </summary>
	public abstract class EventDef : IHasCustomAttribute, IHasSemantic, IHasCustomDebugInformation, IFullName, IMemberDef {
		/// <summary>
		/// The row id in its table
		/// </summary>
		protected uint rid;

		readonly NonRecursiveLock theLock = NonRecursiveLock.Create();

		/// <inheritdoc/>
		public MDToken MDToken => new(Table.Event, rid);

		/// <inheritdoc/>
		public uint Rid {
			get => rid;
			set => rid = value;
		}

		/// <inheritdoc/>
		public int HasCustomAttributeTag => 10;

		/// <inheritdoc/>
		public int HasSemanticTag => 0;

		/// <summary>
		/// From column Event.EventFlags
		/// </summary>
		public EventAttributes Attributes {
			get => (EventAttributes)attributes;
			set => attributes = (int)value;
		}
		/// <summary/>
		protected int attributes;

		/// <summary>
		/// From column Event.Name
		/// </summary>
		[AllowNull]
		public UTF8String Name {
			get => name;
			set => name = UTF8String.EmptyIfNull(value);
		}
		/// <summary>Name. Never <c>null</c>: a subclass that writes it must use <see cref="UTF8String.Empty"/> instead of <c>null</c></summary>
		protected UTF8String name = UTF8String.Empty;

		/// <summary>
		/// From column Event.EventType
		/// </summary>
		public ITypeDefOrRef? EventType {
			get => eventType;
			set => eventType = value;
		}

		/// <summary>
		/// Same as <see cref="EventType"/> but throws a <see cref="NullValueException"/> if it's <c>null</c>. The
		/// type of an event is optional in the metadata (the runtime doesn't use it).
		/// </summary>
		public ITypeDefOrRef EventTypeOrThrow => OrThrowHelper.NotNullOptional(eventType, nameof(EventType));
		/// <summary/>
		protected ITypeDefOrRef? eventType;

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
		public int HasCustomDebugInformationTag => 10;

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
		/// Gets/sets the adder method
		/// </summary>
		public MethodDef? AddMethod {
			get {
				if (!eventMethods_isInitialized)
					InitializeEventMethods();
				return addMethod;
			}
			set {
				if (!eventMethods_isInitialized)
					InitializeEventMethods();
				addMethod = value;
			}
		}

		/// <summary>
		/// Gets/sets the invoker method
		/// </summary>
		public MethodDef? InvokeMethod {
			get {
				if (!eventMethods_isInitialized)
					InitializeEventMethods();
				return invokeMethod;
			}
			set {
				if (!eventMethods_isInitialized)
					InitializeEventMethods();
				invokeMethod = value;
			}
		}

		/// <summary>
		/// Gets/sets the remover method
		/// </summary>
		public MethodDef? RemoveMethod {
			get {
				if (!eventMethods_isInitialized)
					InitializeEventMethods();
				return removeMethod;
			}
			set {
				if (!eventMethods_isInitialized)
					InitializeEventMethods();
				removeMethod = value;
			}
		}

		/// <summary>
		/// Gets the other methods
		/// </summary>
		public IList<MethodDef> OtherMethods {
			get {
				// ResetMethods() could write null to it after the flag was read
				if (eventMethods_isInitialized && otherMethods is IList<MethodDef> list)
					return list;
				return InitializeEventMethods();
			}
		}

		IList<MethodDef> InitializeEventMethods() {
			theLock.Enter();
			try {
				if (eventMethods_isInitialized)
					return otherMethods!;
				if (otherMethods is null)
					InitializeEventMethods_NoLock();
				// A derived class could forget it
				otherMethods ??= [];
				// Must be last: it's a volatile write (a release), so a thread that reads true (a volatile read,
				// an acquire) also sees the methods. Without it, on ARM64 (and other CPUs with a weak memory
				// model), another thread could see the flag (or otherMethods) but not addMethod etc.
				eventMethods_isInitialized = true;
				return otherMethods;
			}
			finally {
				theLock.Exit();
			}
		}

		/// <summary>
		/// Initializes <see cref="otherMethods"/>, <see cref="addMethod"/>,
		/// <see cref="invokeMethod"/> and <see cref="removeMethod"/>.
		/// </summary>
		[MemberNotNull(nameof(otherMethods))]
		protected virtual void InitializeEventMethods_NoLock() =>
			otherMethods = [];

		/// <summary/>
		protected MethodDef? addMethod;
		/// <summary/>
		protected MethodDef? invokeMethod;
		/// <summary/>
		protected MethodDef? removeMethod;
		/// <summary/>
		protected IList<MethodDef>? otherMethods;
		// true if addMethod, invokeMethod, removeMethod and otherMethods are initialized. It's the only field that
		// the getters read before the lock, see InitializeEventMethods()
		volatile bool eventMethods_isInitialized;

		/// <summary>Reset <see cref="AddMethod"/>, <see cref="InvokeMethod"/>, <see cref="RemoveMethod"/>, <see cref="OtherMethods"/></summary>
		protected void ResetMethods() {
			// Both are written under the lock: a thread that initializes the methods at the same time must
			// not see only one of the writes, or the methods would never be read again
			theLock.Enter();
			try {
				eventMethods_isInitialized = false;
				otherMethods = null;
			}
			finally {
				theLock.Exit();
			}
		}

		/// <summary>
		/// <c>true</c> if there are no methods attached to this event
		/// </summary>
		public bool IsEmpty =>
			// The first property access initializes the other fields we access here
			AddMethod is null &&
			removeMethod is null &&
			invokeMethod is null &&
			otherMethods!.Count == 0;

		/// <inheritdoc/>
		public bool HasCustomAttributes => customAttributes is CustomAttributeCollection cas ? cas.Count > 0 : HasCustomAttributes_NoCollection();

		// Called if the collection hasn't been created yet. A class that knows the answer without it
		// doesn't create it: most rows of a file have no custom attributes, and a collection for every
		// one of them that is only asked this question is a lot of memory.
		private protected virtual bool HasCustomAttributes_NoCollection() => CustomAttributes.Count > 0;

		/// <summary>
		/// <c>true</c> if <see cref="OtherMethods"/> is not empty
		/// </summary>
		public bool HasOtherMethods => OtherMethods.Count > 0;

		/// <summary>
		/// Gets/sets the declaring type (owner type)
		/// </summary>
		public TypeDef? DeclaringType {
			get => declaringType2;
			set {
				var currentDeclaringType = DeclaringType2;
				if (currentDeclaringType == value)
					return;
				currentDeclaringType?.Events.Remove(this);   // Will set DeclaringType2 = null
				value?.Events.Add(this); // Will set DeclaringType2 = value
			}
		}

		/// <summary>
		/// Same as <see cref="DeclaringType"/> but throws a <see cref="NullValueException"/> if it's <c>null</c>
		/// </summary>
		public TypeDef DeclaringTypeOrThrow => OrThrowHelper.NotNullOptional(DeclaringType, nameof(DeclaringType));

#pragma warning disable RS0030 // Implements the OrThrow interface member
		ITypeDefOrRef IMemberRef.DeclaringTypeOrThrow => DeclaringTypeOrThrow;
#pragma warning restore RS0030

		/// <inheritdoc/>
		ITypeDefOrRef? IMemberRef.DeclaringType => declaringType2;

		/// <summary>
		/// Called by <see cref="DeclaringType"/> and should normally not be called by any user
		/// code. Use <see cref="DeclaringType"/> instead. Only call this if you must set the
		/// declaring type without inserting it in the declaring type's method list.
		/// </summary>
		public TypeDef? DeclaringType2 {
			get => declaringType2;
			set => declaringType2 = value;
		}
		/// <summary/>
		protected TypeDef? declaringType2;

		/// <inheritdoc/>
		public ModuleDef? Module => declaringType2?.Module;

		/// <summary>
		/// Same as <see cref="Module"/> but throws a <see cref="NullValueException"/> if it's <c>null</c>
		/// </summary>
		public ModuleDef ModuleOrThrow => OrThrowHelper.NotNullOptional(Module, nameof(Module));

		/// <summary>
		/// Gets the full name of the event
		/// </summary>
		public string FullName => FullNameFactory.EventFullName(declaringType2?.FullName, name, eventType, null, null);

		bool IIsTypeOrMethod.IsType => false;
		bool IIsTypeOrMethod.IsMethod => false;
		bool IMemberRef.IsField => false;
		bool IMemberRef.IsTypeSpec => false;
		bool IMemberRef.IsTypeRef => false;
		bool IMemberRef.IsTypeDef => false;
		bool IMemberRef.IsMethodSpec => false;
		bool IMemberRef.IsMethodDef => false;
		bool IMemberRef.IsMemberRef => false;
		bool IMemberRef.IsFieldDef => false;
		bool IMemberRef.IsPropertyDef => false;
		bool IMemberRef.IsEventDef => true;
		bool IMemberRef.IsGenericParam => false;

		/// <summary>
		/// Set or clear flags in <see cref="attributes"/>
		/// </summary>
		/// <param name="set"><c>true</c> if flags should be set, <c>false</c> if flags should
		/// be cleared</param>
		/// <param name="flags">Flags to set or clear</param>
		void ModifyAttributes(bool set, EventAttributes flags) {
			if (set)
				attributes |= (int)flags;
			else
				attributes &= ~(int)flags;
		}

		/// <summary>
		/// Gets/sets the <see cref="EventAttributes.SpecialName"/> bit
		/// </summary>
		public bool IsSpecialName {
			get => ((EventAttributes)attributes & EventAttributes.SpecialName) != 0;
			set => ModifyAttributes(value, EventAttributes.SpecialName);
		}

		/// <summary>
		/// Gets/sets the <see cref="EventAttributes.RTSpecialName"/> bit
		/// </summary>
		public bool IsRuntimeSpecialName {
			get => ((EventAttributes)attributes & EventAttributes.RTSpecialName) != 0;
			set => ModifyAttributes(value, EventAttributes.RTSpecialName);
		}

		/// <inheritdoc/>
		public override string ToString() => FullName;
	}

	/// <summary>
	/// An Event row created by the user and not present in the original .NET file
	/// </summary>
	public class EventDefUser : EventDef {
		/// <summary>
		/// Default constructor
		/// </summary>
		public EventDefUser() {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name</param>
		public EventDefUser(UTF8String? name)
			: this(name, null, 0) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name</param>
		/// <param name="type">Type</param>
		public EventDefUser(UTF8String? name, ITypeDefOrRef? type)
			: this(name, type, 0) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name</param>
		/// <param name="type">Type</param>
		/// <param name="flags">Flags</param>
		public EventDefUser(UTF8String? name, ITypeDefOrRef? type, EventAttributes flags) {
			this.name = UTF8String.EmptyIfNull(name);
			eventType = type;
			attributes = (int)flags;
		}
	}

	/// <summary>
	/// Created from a row in the Event table
	/// </summary>
	sealed class EventDefMD : EventDef, IMDTokenProviderMD {
		internal ModuleDefMD ReaderModule { get; }

		/// <inheritdoc/>
		public uint OrigRid { get; }

		private protected override bool HasCustomAttributes_NoCollection() {
			// The collection is created if it won't be empty: the rows are only searched for once
			var tmp = ReaderModule.TryCreateCustomAttributeCollection(Table.Event, OrigRid);
			if (tmp is null)
				return false;
			return (Interlocked.CompareExchange(ref customAttributes, tmp, null) ?? tmp).Count > 0;
		}

		/// <inheritdoc/>
		protected override void InitializeCustomAttributes() {
			var tmp = ReaderModule.CreateCustomAttributeCollection(Table.Event, OrigRid);
			Interlocked.CompareExchange(ref customAttributes, tmp, null);
		}

		/// <inheritdoc/>
		protected override void InitializeCustomDebugInfos() {
			var list = new List<PdbCustomDebugInfo>();
			ReaderModule.InitializeCustomDebugInfos(new MDToken(MDToken.Table, OrigRid), new GenericParamContext(declaringType2), list);
			Interlocked.CompareExchange(ref customDebugInfos, list, null);
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="readerModule">The module which contains this <c>Event</c> row</param>
		/// <param name="rid">Row ID</param>
		public EventDefMD(ModuleDefMD readerModule, uint rid) {
			OrigRid = rid;
			this.rid = rid;
			ReaderModule = readerModule;
			bool b = readerModule.TablesStream.TryReadEventRow(OrigRid, out var row);
			Debug2.Assert(b);
			attributes = row.EventFlags;
			name = readerModule.StringsStream.ReadNoNull(row.Name);
			declaringType2 = readerModule.GetOwnerType(this);
			eventType = readerModule.ResolveTypeDefOrRef(row.EventType, new GenericParamContext(declaringType2));
		}

		internal EventDefMD InitializeAll() {
			MemberMDInitializer.Initialize(Attributes);
			MemberMDInitializer.Initialize(Name);
			MemberMDInitializer.Initialize(EventType);
			// CustomAttributes isn't initialized: this is called by the owner's list (holding its lock) when there's more
			// than one owner, and reading a CA can read other lists, eg. an enum's fields (recursive lock).
			MemberMDInitializer.Initialize(AddMethod);
			MemberMDInitializer.Initialize(InvokeMethod);
			MemberMDInitializer.Initialize(RemoveMethod);
			MemberMDInitializer.Initialize(OtherMethods);
			MemberMDInitializer.Initialize(DeclaringType);
			return this;
		}

		/// <summary>
		/// <c>true</c> if the event was moved to another type (or removed) before its methods were read. They could've been
		/// removed too, and code that doesn't use them doesn't know that they exist.
		/// </summary>
		internal bool WasMovedBeforeRead { get; private set; }

		/// <inheritdoc/>
		protected override void InitializeEventMethods_NoLock() {
			IList<MethodDef> newOtherMethods;
			// The event could've been moved to another type since the module was loaded
			var origDeclaringType = declaringType2 is null ? null : ReaderModule.GetOwnerType(this) ?? declaringType2;
			WasMovedBeforeRead = origDeclaringType != declaringType2;
			if (origDeclaringType is not TypeDefMD dt)
				newOtherMethods = [];
			else
				dt.InitializeEvent(this, out addMethod, out invokeMethod, out removeMethod, out newOtherMethods);
			otherMethods = newOtherMethods;
		}
	}
}
