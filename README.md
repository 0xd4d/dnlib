# dnlib [![NuGet](https://img.shields.io/nuget/v/dnlib.svg)](https://www.nuget.org/packages/dnlib/) [![GitHub CI](https://github.com/0xd4d/dnlib/actions/workflows/build.yml/badge.svg?branch=master)](https://github.com/0xd4d/dnlib/actions/workflows/build.yml) [![codecov](https://codecov.io/gh/0xd4d/dnlib/branch/master/graph/badge.svg)](https://codecov.io/gh/0xd4d/dnlib)

.NET module/assembly reader/writer library

Opening a .NET assembly/module
------------------------------

First of all, the important namespaces are `dnlib.DotNet` and `dnlib.DotNet.Emit`. `dnlib.DotNet.Emit` is only needed if you intend to read/write method bodies. All the examples below assume you have the appropriate using statements at the top of each source file:

```C#
    using dnlib.DotNet;
    using dnlib.DotNet.Emit;
```

ModuleDefMD is the class that is created when you open a .NET module. It has several `Load()` methods that will create a ModuleDefMD instance. If it's not a .NET module/assembly, a `BadImageFormatException` will be thrown.

Read a .NET module from a file:

```C#
    // Create a default assembly resolver and type resolver and pass it to Load().
    // If it's a .NET Core assembly, you'll need to disable GAC loading and add
    // .NET Core reference assembly search paths.
    ModuleContext modCtx = ModuleDef.CreateModuleContext();
    ModuleDefMD module = ModuleDefMD.Load(@"C:\path\to\file.exe", modCtx);
```

Read a .NET module from a byte array:

```C#
    byte[] data = System.IO.File.ReadAllBytes(@"C:\path\of\file.dll");
    // See comment above about the assembly resolver
    ModuleContext modCtx = ModuleDef.CreateModuleContext();
    ModuleDefMD module = ModuleDefMD.Load(data, modCtx);
```

You can also pass in a Stream instance. The file can also be a Webcil file, eg. an assembly of a published Blazor WebAssembly app (`.wasm`). `Write()` writes it as a normal .NET assembly.

To read the file of a System.Reflection.Module, pass in its file name:

```C#
    System.Reflection.Module reflectionModule = typeof(void).Module;	// Get mscorlib.dll's module
    // See comment above about the assembly resolver
    ModuleContext modCtx = ModuleDef.CreateModuleContext();
    ModuleDefMD module = ModuleDefMD.Load(reflectionModule.FullyQualifiedName, modCtx);
```

`ModuleDefMD.LoadUnsafe()` reads a module that is in memory, from an address (HINSTANCE) or from a System.Reflection.Module. Use it if the module has no file or if you need what's in memory, eg. if the code was decrypted after the module was loaded. It's unsafe: if dnlib reads memory that isn't mapped (eg. the image layout is wrong or the PE headers were changed), that's an access violation, which can't be caught, and the process is terminated.

To get the assembly, use its Assembly property:

```C#
    var asm = module.Assembly;	// AssemblyDef or null if it's a netmodule
    Console.WriteLine("Assembly: {0}", asm);
```

If it's an obfuscated Unity/Mono assembly, you need to create a `ModuleCreationOptions` instance and write `CLRRuntimeReaderKind.Mono` to `ModuleCreationOptions.Runtime` and pass in this `ModuleCreationOptions` instance to one of the `ModuleDefMD.Load(...)` methods.

A module loaded from a file is memory mapped. `module.Dispose()` unmaps it, so don't use the module or anything that came from it after that, eg. a type or resource that you moved to another module, or a `DataReader`. Reading unmapped memory crashes the process, and some reads silently return no data (eg. a resource is written with 0 bytes). You don't have to keep a reference to the module while you use a `DataReader` that you got from it: the file stays mapped until the reader is garbage collected too. A module loaded from a `byte[]` isn't memory mapped: using it after `Dispose()` still gives wrong results, but it can't crash the process.

Editing a module that was read from a file
------------------------------------------

Most of a module is read when it's needed, eg. a type's custom attributes are read when you use `CustomAttributes` or when the module is written. You can rename, move and remove types and members before that: names and owners in the file are looked up with the original names and owners.

Some data also depends on something else that you can edit. If you change the signature of a custom attribute's constructor, the type (or its size) of a field that has an `InitialValue`, or an enum of another module that the custom attributes of this module use, call `module.LoadEverything()` before the first edit. It reads the whole module, including all method bodies, so it's slower and needs more memory.

```C#
    ModuleDefMD module = ModuleDefMD.Load(@"C:\path\to\file.exe", modCtx);
    module.LoadEverything();
    // Edit the module
```

Saving a .NET assembly/module
-----------------------------

Use `module.Write()`. It can save the assembly to a file or a Stream.

```C#
    module.Write(@"C:\saved-assembly.dll");
```

If it's a C++/CLI assembly, you should use `NativeWrite()`, also if it was compiled with `/clr:pure` and only has IL code: its C++ initializers don't run if it's saved with `Write()` (a warning is logged). `Write()` writes a ReadyToRun assembly (it has IL code and native code compiled from it) as an IL only assembly without the native code. If the IL code of compiled methods was removed (`ModuleDefMD.HasStrippedILBodies`), those methods can't be executed in the new file (a warning is logged).

```C#
    module.NativeWrite(@"C:\saved-assembly.dll");
```

To detect it at runtime, use this code:

```C#
    // The field is in C++/CLI assemblies, also if they were compiled with /clr:pure
    if (module.IsILOnly && module.GlobalType?.FindField("__xc_ma_a") is null) {
    	// This assembly has only IL code, and no native code (eg. it's a C# or VB assembly)
    	module.Write(@"C:\saved-assembly.dll");
    }
    else {
    	// This assembly has native code (eg. C++/CLI)
    	module.NativeWrite(@"C:\saved-assembly.dll");
    }
```

PDB files
---------

PDB files are read from disk by default. You can change this behaviour by creating a `ModuleCreationOptions` and passing it in to the code that creates a module.

To save a PDB file, create a `ModuleWriterOptions` / `NativeModuleWriterOptions` and set its `WritePdb` property to `true`. By default, it will create a PDB file with the same name as the output assembly but with a `.pdb` extension. You can override this by writing the PDB file name to `PdbFileName` or writing your own stream to `PdbStream`. If `PdbStream` is initialized, `PdbFileName` should also be initialized because the name of the PDB file will be written to the PE file.

```C#
    // Create a default assembly resolver and type resolver
    ModuleContext modCtx = ModuleDef.CreateModuleContext();
    var mod = ModuleDefMD.Load(@"C:\myfile.dll", modCtx);
    // ...
    var wopts = new dnlib.DotNet.Writer.ModuleWriterOptions(mod);
    wopts.WritePdb = true;
    // wopts.PdbFileName = @"C:\out2.pdb";	// Set other file name
    mod.Write(@"C:\out.dll", wopts);
```

dnlib supports Windows PDBs, portable PDBs and embedded portable PDBs.

Windows PDBs
------------

It's only possible to write Windows PDBs on Windows (portable PDBs can be written on any OS). dnlib has a managed Windows PDB reader that supports all OSes.

There are two *native* Windows PDB reader and writer implementations, the old `diasymreader.dll` that ships with .NET Framework and `Microsoft.DiaSymReader.Native` which has been updated with more features and bug fixes.

dnlib will use `Microsoft.DiaSymReader.Native` if it exists and fall back to `diasymreader.dll` if needed. `PdbReaderOptions` and `PdbWriterOptions` can be used to disable one of them.

`Microsoft.DiaSymReader.Native` is a NuGet package with 32-bit and 64-bit native DLLs. You have to add a reference to this NuGet package if you want dnlib to use it. dnlib doesn't add a reference to it.

Strong name signing an assembly
-------------------------------

Use the following code to strong name sign the assembly when saving it:

```C#
    using dnlib.DotNet.Writer;
    ...
    // Open or create an assembly
    ModuleDef mod = ModuleDefMD.Load(.....);
    
    // Create writer options
    var opts = new ModuleWriterOptions(mod);
    
    // Open or create the strong name key
    var signatureKey = new StrongNameKey(@"c:\my\file.snk");
    
    // This method will initialize the required properties
    opts.InitializeStrongNameSigning(mod, signatureKey);
    
    // Write and strong name sign the assembly
    mod.Write(@"C:\out\file.dll", opts);
```

Enhanced strong name signing an assembly
----------------------------------------

See this [MSDN article](http://msdn.microsoft.com/en-us/library/hh415055.aspx) for info on enhanced strong naming.

Enhanced strong name signing without key migration:

```C#
    using dnlib.DotNet.Writer;
    ...
    // Open or create an assembly
    ModuleDef mod = ModuleDefMD.Load(....);
    
    // Open or create the signature keys
    var signatureKey = new StrongNameKey(....);
    var signaturePubKey = new StrongNamePublicKey(....);
    
    // Create module writer options
    var opts = new ModuleWriterOptions(mod);
    
    // This method will initialize the required properties
    opts.InitializeEnhancedStrongNameSigning(mod, signatureKey, signaturePubKey);
    
    // Write and strong name sign the assembly
    mod.Write(@"C:\out\file.dll", opts);
```

Enhanced strong name signing with key migration:

```C#
    using dnlib.DotNet.Writer;
    ...
    // Open or create an assembly
    ModuleDef mod = ModuleDefMD.Load(....);
    
    // Open or create the identity and signature keys
    var signatureKey = new StrongNameKey(....);
    var signaturePubKey = new StrongNamePublicKey(....);
    var identityKey = new StrongNameKey(....);
    var identityPubKey = new StrongNamePublicKey(....);
    
    // Create module writer options
    var opts = new ModuleWriterOptions(mod);
    
    // This method will initialize the required properties and add
    // the required attribute to the assembly.
    opts.InitializeEnhancedStrongNameSigning(mod, signatureKey, signaturePubKey, identityKey, identityPubKey);
    
    // Write and strong name sign the assembly
    mod.Write(@"C:\out\file.dll", opts);
```

Exporting managed methods (DllExport)
-------------------------------------

dnlib supports exporting managed methods so the managed DLL file can be loaded by native code and then executed. .NET Framework supports this feature, but there's no guarantee that other CLRs (eg. .NET Core or Mono/Unity) support this feature.
In case of .NET Core please be aware that `ijwhost.dll` has to be loaded prior to calling your exported method and that ijwhost currently (as of .NET Core 3.0) does not work if the calling app is self-contained.

The `MethodDef` class has an `ExportInfo` property. If it gets initialized, the method gets exported when saving the module with `Write()`. At most 65536 (2^16) methods can be exported. This is a PE file limitation, not a dnlib limitation.

Exported methods should not be generic.

`NativeWrite()` keeps the native code of the original file, so it only supports some changes:

| Change | `Write()` | `NativeWrite()` |
|--------|-----------|-----------------|
| Export a method that wasn't exported | Yes | No, a warning is logged |
| Change the name or ordinal of an exported method | Yes | Yes |
| Don't export a method anymore (set `ExportInfo` to `null`) | Yes | Yes |
| Change `ExportInfo.Options` | Yes | No, a warning is logged |
| Exported native functions (C++/CLI) | They're lost | They're kept |

If a method is exported more than once (`NativeWrite()` only), `ExportInfo` is its last export. A new name or ordinal only changes that export, but `null` removes all of them.

The method's calling convention should be changed to eg. stdcall, or cdecl, by adding an optional modifier to `MethodDef.MethodSig.RetType`. It must be a `System.Runtime.CompilerServices.CallConvCdecl`, `System.Runtime.CompilerServices.CallConvStdcall`, `System.Runtime.CompilerServices.CallConvThiscall`, or a `System.Runtime.CompilerServices.CallConvFastcall`, eg.:

```C#
var type = method.MethodSig.RetType;
type = new CModOptSig(module.CorLibTypes.GetTypeRef("System.Runtime.CompilerServices", "CallConvCdecl"), type);
method.MethodSig.RetType = type;
```

Requirements:

- The assembly platform must be x86, x64, IA-64, ARM or ARM64. AnyCPU assemblies are not supported. This is as simple as changing (if needed) `ModuleWriterOptions.PEHeadersOptions.Machine` when saving the file. x86 files should set `32-bit required` flag and clear `32-bit preferred` flag in the COR20 header.
- `ModuleWriterOptions.Cor20HeaderOptions.Flags`: The `IL Only` bit must be cleared.
- It must be a DLL file (see `ModuleWriterOptions.PEHeadersOptions.Characteristics`). The file will fail to load at runtime if it's an EXE file.

NOTE: VS' debugger crashes if there's a `DebuggableAttribute` attribute and if the first ctor arg is 0x107. The workaround is to clear the `EnableEditAndContinue` bit:

```C#
var ca = module.Assembly?.CustomAttributes.Find("System.Diagnostics.DebuggableAttribute");
if (ca is not null && ca.ConstructorArguments.Count == 1) {
    var arg = ca.ConstructorArguments[0];
    // VS' debugger crashes if value == 0x107, so clear EnC bit
    if (arg.Type?.FullName == "System.Diagnostics.DebuggableAttribute/DebuggingModes" && arg.Value is int value && value == 0x107) {
        arg.Value = value & ~(int)DebuggableAttribute.DebuggingModes.EnableEditAndContinue;
        ca.ConstructorArguments[0] = arg;
    }
}
```

See the following issues: [#271](https://github.com/0xd4d/dnlib/issues/271), [#172](https://github.com/0xd4d/dnlib/issues/172)

Type classes
------------

The metadata has three type tables: `TypeRef`, `TypeDef`, and `TypeSpec`. The classes dnlib use are called the same. These three classes all implement `ITypeDefOrRef`.

There's also type signature classes. The base class is `TypeSig`. You'll find `TypeSig`s in method signatures (return type and parameter types) and locals. The `TypeSpec` class also has a `TypeSig` property.

All of these types implement `IType`.

`TypeRef` is a reference to a type in (usually) another assembly.

`TypeDef` is a type definition and it's a type defined in some module. This class does *not* derive from `TypeRef`. :)

`TypeSpec` can be a generic type, an array type, etc.

`TypeSig` is the base class of all type signatures (found in method sigs and locals). It has a `Next` property that points to the next `TypeSig`. Eg. a Byte[] would first contain a `SZArraySig`, and its `Next` property would point to Byte signature.

`CorLibTypeSig` is a simple corlib type. You don't create these directly. Use eg. `module.CorLibTypes.Int32` to get a System.Int32 type signature.

`ValueTypeSig` is used when the next class is a value type.

`ClassSig` is used when the next class is a reference type.

`GenericInstSig` is a generic instance type. It has a reference to the generic type (a `TypeDef` or a `TypeRef`) and the generic arguments.

`PtrSig` is a pointer sig.

`ByRefSig` is a by reference type.

`ArraySig` is a multi-dimensional array type. Most likely when you create an array, you should use `SZArraySig`, and *not* `ArraySig`.

`SZArraySig` is a single dimension, zero lower bound array. In C#, a `byte[]` is a `SZArraySig`, and *not* an `ArraySig`.

`GenericVar` is a generic type variable.

`GenericMVar` is a generic method variable.

Some examples if you're not used to the way type signatures are represented in metadata:

```C#
    ModuleDef mod = ....;
    
    // Create a byte[]
    SZArraySig array1 = new SZArraySig(mod.CorLibTypes.Byte);
    
    // Create an int[][]
    SZArraySig array2 = new SZArraySig(new SZArraySig(mod.CorLibTypes.Int32));
    
    // Create an int[,]
    ArraySig array3 = new ArraySig(mod.CorLibTypes.Int32, 2);
    
    // Create an int[*] (one-dimensional array)
    ArraySig array4 = new ArraySig(mod.CorLibTypes.Int32, 1);
    
    // Create a Stream[]. Stream is a reference class so it must be enclosed in a ClassSig.
    // If it were a value type, you would use ValueTypeSig instead.
    TypeRef stream = new TypeRefUser(mod, "System.IO", "Stream", mod.CorLibTypes.AssemblyRef);
    SZArraySig array5 = new SZArraySig(new ClassSig(stream));
```

Sometimes you must convert an `ITypeDefOrRef` (`TypeRef`, `TypeDef`, or `TypeSpec`) to/from a `TypeSig`. There's extension methods you can use:

```C#
    // array5 is defined above
    var type1 = array5.ToTypeDefOrRef();	// ITypeDefOrRef
    var type2 = type1.ToTypeSig();	// TypeSig
```

Naming conventions of metadata table classes
--------------------------------------------

For most tables in the metadata, there's a corresponding dnlib class with the exact same or a similar name. Eg. the metadata has a `TypeDef` table, and dnlib has a `TypeDef` class. Some tables don't have a class because they're referenced by other classes, and that information is part of some other class. Eg. the `TypeDef` class contains all its properties and events, even though the `TypeDef` table has no property or event column.

For each of these table classes, there's an abstract base class, and two sub classes. These sub classes are named the same as the base class but ends in either `MD` (for classes created from the metadata) or `User` (for classes created by the user). Eg. `TypeDef` is the base class, and it has two sub classes `TypeDefMD` which is auto-created from metadata, and `TypeRefUser` which is created by the user when adding user types. Most of the XyzMD classes are internal and can't be referenced directly by the user. They're created by `ModuleDefMD` (which is the only public `MD` class). All XyzUser classes are public.

Metadata table classes
----------------------

Here's a list of the most common metadata table classes

`AssemblyDef` is the assembly class.

`AssemblyRef` is an assembly reference.

`EventDef` is an event definition. Owned by a `TypeDef`.

`FieldDef` is a field definition. Owned by a `TypeDef`.

`GenericParam` is a generic parameter (owned by a `MethodDef` or a `TypeDef`)

`MemberRef` is what you create if you need a field reference or a method reference.

`MethodDef` is a method definition. It usually has a `CilBody` with CIL instructions. Owned by a `TypeDef`.

`MethodSpec` is a instantiated generic method.

`ModuleDef` is the base module class. When you read an existing module, a `ModuleDefMD` is created.

`ModuleRef` is a module reference.

`PropertyDef` is a property definition. Owned by a `TypeDef`.

`TypeDef` is a type definition. It contains a lot of interesting stuff, including methods, fields, properties, etc.

`TypeRef` is a type reference. Usually to a type in another assembly.

`TypeSpec` is a type specification, eg. an array, generic type, etc.

Method classes
--------------

The following are the method classes: `MethodDef`, `MemberRef` (method ref) and `MethodSpec`. They all implement `IMethod`.

Field classes
-------------

The following are the field classes: `FieldDef` and `MemberRef` (field ref). They both implement `IField`.

Comparing types, methods, fields, etc
-------------------------------------

dnlib has a `SigComparer` class that can compare any type with any other type. Any method with any other method, etc. It also has several pre-created `IEqualityComparer<T>` classes (eg. `TypeEqualityComparer`, `FieldEqualityComparer`, etc) which you can use if you intend to eg. use a type as a key in a `Dictionary<TKey, TValue>`.

The `SigComparer` class can also compare types with `System.Type`, methods with `System.Reflection.MethodBase`, etc.

It has many options you can set, see `SigComparerOptions`. The default options is usually good enough, though.

```C#
    // Compare two types
    TypeRef type1 = ...;
    TypeDef type2 = ...;
    if (new SigComparer().Equals(type1, type2))
    	Console.WriteLine("They're equal");

    // Use the type equality comparer
    Dictionary<IType, int> dict = new Dictionary<IType, int>(TypeEqualityComparer.Instance);
    TypeDef type3 = ...;
    dict.Add(type3, 10);

    // Compare a `TypeRef` with a `System.Type`
    TypeRef type4 = ...;
    if (new SigComparer().Equals(type4, typeof(int)))
    	Console.WriteLine("They're equal");
```

It has many `Equals()` and `GetHashCode()` overloads.

.NET Resources
--------------

There's three types of .NET resource, and they all derive from the common base class `Resource`. `ModuleDef.Resources` is a list of all resources the module owns.

`EmbeddedResource` is a resource that has data embedded in the owner module. This is the most common type of resource and it's probably what you want.

`AssemblyLinkedResource` is a reference to a resource in another assembly.

`LinkedResource` is a reference to a resource on disk.

Win32 resources
---------------

`ModuleDef.Win32Resources` can be null or a `Win32Resources` instance. You can add/remove any Win32 resource blob. dnlib doesn't try to parse these blobs.

Parsing method bodies
---------------------

This is usually only needed if you have decrypted a method body. If it's a standard method body, you can use `MethodBodyReader.Create()`. If it's similar to a standard method body, you can derive a class from `MethodBodyReaderBase` and override the necessary methods.

Resolving references
--------------------

`TypeRef.Resolve()` and `MemberRef.Resolve()` both use `module.Context.Resolver` to resolve the type, field or method. The custom attribute parser code may also resolve type references.

If you call `Resolve()` or read custom attributes, you should initialize module.Context to a `ModuleContext`. It should normally be shared between all modules you open.

```C#
    // You should pass this context to ModuleDefMD.Load(), but you can also write
    // it to `module.Context`
    ModuleContext modCtx = ModuleDef.CreateModuleContext();
    // It creates the default assembly resolver
    AssemblyResolver asmResolver = (AssemblyResolver)modCtx.AssemblyResolver;

    // Enable the TypeDef cache for all assemblies that are loaded
    // by the assembly resolver. Only enable it if all auto-loaded
    // assemblies are read-only.
    asmResolver.EnableTypeDefCache = true;
```

All assemblies that you yourself open should be added to the assembly resolver cache.

```C#
    ModuleDefMD mod = ModuleDefMD.Load(...);
    mod.Context = modCtx;	// Use the previously created (and shared) context
    // AssemblyResolver and DotNetAssemblyResolver are ICachingAssemblyResolvers
    ((ICachingAssemblyResolver)mod.Context.AssemblyResolver).AddToCache(mod);
```

`AssemblyResolver` resolves like .NET Framework and Mono (GAC, framework redirects, the app's directory). .NET (.NET Core, .NET 5 and later) resolves differently: the .NET host finds the app's frameworks (`app.runtimeconfig.json`, roll forward) and makes a list of the app's and the frameworks' assemblies (`*.deps.json`), and the runtime finds an assembly by its simple name in that list. `DotNetAssemblyResolver` does the same. `AssemblyResolverFactory` creates the right resolver for an assembly: if it's in a .NET app's directory, it resolves like that app, else its target framework decides (a .NET library uses the installed frameworks of its .NET version, a .NET Standard library the latest installed .NET).

```C#
    // A DLL that you don't know is a .NET Framework or a .NET assembly. The factory reads the loaded module
    // (not the file again), adds it to the resolver's cache and sets its Context.
    ModuleDefMD mod = ModuleDefMD.Load(filename);
    AssemblyResolverFactory.SetModuleContext(mod);

    // Or: all assemblies of a .NET app resolve like the app (app.dll is next to app.runtimeconfig.json).
    // Add the modules you load to the cache, else a reference to one of them loads a second copy.
    ICachingAssemblyResolver asmResolver = AssemblyResolverFactory.CreateForApp(@"C:\path\to\app.dll");
    ModuleDefMD appMod = ModuleDefMD.Load(@"C:\path\to\app.dll", asmResolver.DefaultModuleContext);
    asmResolver.AddToCache(appMod);
```

`AssemblyResolverFactory.Create(filename)` and `CreateForApp(filename)` only differ in the app search: `Create` searches the file's directory for the app it belongs to (eg. a plugin DLL in an app's directory), `CreateForApp` uses the file itself as the app (or its app host's app).

The assemblies of a published Blazor WebAssembly app are Webcil files (`.wasm`). Both resolvers also search for them, but only if the module with the reference is a Webcil file (eg. `System.Linq.z6qijwf690.wasm` in its directory, the .NET SDK adds the fingerprint). Set `SearchWebcilFiles` to `false` to disable it.

A .NET Framework app can have a config file (`app.exe.config`) that redirects assembly references to other versions (`<bindingRedirect>`), tells where an assembly's file is (`<codeBase>`) and adds directories (`<probing>`). `AssemblyResolver` uses the app's directory and its config file for all references if it knows the app: `AssemblyResolverFactory` sets it if the file is a .NET Framework EXE (or with `CreateForApp`), or call `SetApplication()`:

```C#
    AssemblyResolver asmResolver = new AssemblyResolver();
    asmResolver.DefaultModuleContext = new ModuleContext(asmResolver);
    // Sets ApplicationBase (the directory), ConfigurationFile (app.exe.config) and
    // Is64BitProcess (the GAC has 32-bit and 64-bit directories)
    asmResolver.SetApplication(@"C:\path\to\app.exe");
    // A reference of a DLL in another directory (eg. a plugin) is now also found in the app's directory
    ModuleDefMD pluginMod = ModuleDefMD.Load(@"C:\path\to\plugins\plugin.dll", asmResolver.DefaultModuleContext);
    asmResolver.AddToCache(pluginMod);
```

Without an app, only the directory of the module that has the reference is searched (and the GAC). A reference without a public key token is a reference to any version of the assembly (the CLR doesn't check the version of an assembly without a strong name). By default, another version is found if the version of the reference doesn't exist. Set `FindExactMatch` to only find an assembly that matches the reference exactly. That's not always the assembly that the CLR would load: the framework redirects are turned off too, so eg. a reference to `System.Net.Http` 4.2.0.0, which the CLR redirects to .NET Framework's 4.0.0.0, isn't found.

If the app is a .NET Framework 4.x app, the references of its .NET Framework 1.x-3.5 libraries resolve to the .NET Framework 4.x assemblies, like in the app's process. The app's file has the CLR version, `<supportedRuntime>` in the config file isn't used: an app that was compiled for .NET Framework 2.0-3.5 is resolved like it runs on .NET Framework 3.5.

Create one assembly resolver per app. The assembly resolver automatically inserts resolved assemblies into its cache. If every assembly gets its own assembly resolver, you'll likely get the same assembly loaded in each assembly resolver and you're wasting memory.

Resolving types, methods, etc from metadata tokens
--------------------------------------------------

`ModuleDefMD` has several `ResolveXXX()` methods, eg. `ResolveTypeDef()`, `ResolveMethod()`, etc.

Creating mscorlib type references
---------------------------------

Every module has a `CorLibTypes` property. It has references to a few of the simplest types such as all integer types, floating point types, Object, String, etc. If you need a type that's not there, you must create it yourself, eg.:

```C#
    TypeRef consoleRef = new TypeRefUser(mod, "System", "Console", mod.CorLibTypes.AssemblyRef);
```

Importing runtime types, methods, fields
----------------------------------------

To import a `System.Type`, `System.Reflection.MethodInfo`, `System.Reflection.FieldInfo`, etc into a module, use the `Importer` class.

```C#
    Importer importer = new Importer(mod);
    ITypeDefOrRef consoleRef = importer.Import(typeof(System.Console));
    IMethod writeLine = importer.Import(typeof(System.Console).GetMethod("WriteLine", new[] { typeof(string) })!);
```

You can also use it to import types, methods etc from another `ModuleDef`.

All imported types, methods etc will be references to the original assembly. I.e., it won't add the imported `TypeDef` to the target module. It will just create a `TypeRef` to it.

Using decrypted methods
-----------------------

If `ModuleDefMD.MethodDecrypter` is initialized, `ModuleDefMD` will call it and check whether the method has been decrypted. If it has, it calls `IMethodDecrypter.GetMethodBody()` which you should implement. Return the new `MethodBody`. `GetMethodBody()` should usually call `MethodBodyReader.Create()` which does the actual parsing of the CIL code.

It's also possible to override `ModuleDefMD.ReadUserString()`. This method is called by the CIL parser when it finds a `Ldstr` instruction. If `ModuleDefMD.StringDecrypter` is not null, its `ReadUserString()` method is called with the string token. Return the decrypted string or null if it should be read from the `#US` heap.

Low level access to the metadata
--------------------------------

The low level classes are in the `dnlib.DotNet.MD` namespace.

Open an existing .NET module/assembly and you get a ModuleDefMD. It has several properties, eg. `StringsStream` is the #Strings stream.

The `Metadata` property gives you full access to the metadata.

To get a list of all valid TypeDef rids (row IDs), use this code:

```C#
    using dnlib.DotNet.MD;
    // ...
    ModuleDefMD mod = ModuleDefMD.Load(...);
    RidList typeDefRids = mod.Metadata.GetTypeDefRidList();
    for (int i = 0; i < typeDefRids.Count; i++)
    	Console.WriteLine("rid: {0}", typeDefRids[i]);
```

You don't need to create a `ModuleDefMD`, though. See `MetadataFactory`.

Credits
-------

Big thanks to [Ki](https://github.com/yck1509) for writing the managed Windows PDB reader!

[List of all contributors](https://github.com/0xd4d/dnlib/graphs/contributors)
