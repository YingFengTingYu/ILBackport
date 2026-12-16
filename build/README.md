# ILBackport.Build

Build a .NET Framework 3.5 or Windows Phone 7.1 copy of a .NET 10 class library. The converter runs after the normal build and rewrites supported IL and framework calls. Your existing .NET 10 output stays in place.

**Preview for Windows.** Install the .NET 10 SDK on the build machine. For desktop conversion, enable .NET Framework 3.5 and install its reference assemblies. The desktop application runs on CLR 2. For [Windows Phone 7.1](#windows-phone-71), supply the phone SDK reference directory and use `<ILBackportTarget>wp7</ILBackportTarget>`.

## Try it

Run `dotnet new classlib -n Scores -f net10.0`. Add the following inside the `Project` element of `Scores/Scores.csproj`. You can also use an existing `net10.0` or `net10.0-windows` class library.

```xml
<PropertyGroup>
  <ILBackportTarget>net35</ILBackportTarget>
</PropertyGroup>
<ItemGroup>
  <PackageReference Include="ILBackport.Build" Version="0.1.0-preview.22" PrivateAssets="all" />
</ItemGroup>
```

Replace `Scores/Class1.cs` with this code.

```csharp
public static class Score
{
    public static int Limit(int value) => System.Math.Clamp(value, 0, 100);
}
```

Run `dotnet build Scores -c Release` from the parent directory. In the project directory you will find these files.

| Path | Contents |
| --- | --- |
| `bin/Release/net10.0/Scores.dll` | Original library |
| `bin/Release/ilbackport/net10.0/net35/Scores/Scores.dll` | Converted library |
| `bin/Release/ilbackport/net10.0/net35/Scores/Legacy.dll` | Compatibility runtime, including the implementation used by `Math.Clamp` |

Reference the converted `Scores.dll` and `Legacy.dll` in a .NET Framework 3.5 application. Calling `Score.Limit(123)` should return `100`. For deployment, copy the DLLs listed in the `Outputs` section of `build.json` and include the license for the runtime. The build tool runs only on the build machine.

## Unsafe IL on .NET Framework 3.5

This preview preserves supported pointer and stack allocation instructions by default for trusted desktop inputs. Use `<ILBackportAllowUnsafe>false</ILBackportAllowUnsafe>` to request managed conversion. The equivalent JSON profile option is `"AllowUnsafe": false`. The build property takes precedence. Use one mode throughout a project graph. MSBuild selects the corresponding `Legacy.dll`. A change of mode invalidates the cached conversion.

The native runtime represents external storage with a pointer and an element count. Array slices keep their managed owner and offset. Existing `fixed` blocks pin the array when needed. The caller must keep native allocations alive. A raw pointer obtained from a managed reference without a pin remains unsafe. Static managed function pointers with supported scalar or pointer signatures are allowed on unsafe net35. Native imports and unmanaged stdcall still require a separate desktop interop profile. Windows Phone and explicit managed address conversions always require safe mode.

## Inline arrays

For native net35, set `"InferNativeInlineBorrows": true` to discover synchronous uses of supported private inline arrays. The converter follows a view through local variables, branches, loops, slices, direct calls in the same module and references returned to the caller. A local uses its existing storage. A field reached through a stable by-reference parameter shares one pin for that parameter until the method exits.

Unproven uses such as saving a view in a field, passing it to a delegate or exporting a raw pointer fail conversion. See `InlineBorrows` in the report for source offsets, checked arguments, returned aliases and pin counts. The older `NativeInlineBorrows` list selects individual methods and requires the same checks. Choose only one mode.

For strict unsafe net35 ports, `"LowerSpanReturns": true` changes the binary interface of supported inline array methods. For example, `Span<int> Edit()` becomes `ref int Edit(out int viewLength)`. A read-only view returns `ref readonly int`. Convert the producer first. List it in the consumer's `References` and supply its converted DLL. Enable the option in each library that forwards a returned view. See `SpanReturns` in the report for changed signatures.

The converter accepts checked indexing, lengths, empty checks, simple slices and selected direct returns from stable storage. The CLR tracks the interior reference if the containing object moves. The option excludes arbitrary span parameters, unknown callees and views escaping a local stack frame. A directly compiled desktop consumer must use the new signature and respect the returned length.

## Dependencies and diagnostics

Use `"PublicApiRoots": true` for strict library conversion when you want to select public and protected APIs and their dependencies. Add private reflection entry points to `MethodRoots`. Types in `ExternalTypes` need a matching implementation in the supplied runtime. Check the report for omitted members.

On unsafe net35, `"CheckedGenericCasts": true` permits open generic `Unsafe.As<TFrom,TTo>(ref value)` calls with runtime checks. Both types must have equal width and contain no managed references. An incompatible instantiation throws `ArgumentException`. Pointer lifetimes, alignment and bounds remain the caller's responsibility.

- For project dependencies, keep the modern `ProjectReference` and opt in each project. List referenced assembly names in the consuming project's JSON profile, for example `{"Target":"net35","References":["Shared"]}`. Set `ILBackportProfile` to the path of that file.
- To supply an existing CLR 2 helper, list its assembly name in `References` and add an `ILBackportSupport` item pointing to its DLL. External packages require compatible assemblies or explicit adaptations.
- Set `ILBackportClrDir` and `ILBackportRefDir` if your CLR 2 and .NET Framework 3.5 reference assemblies are outside the default Windows locations.
- Conversion is opt-in. Leave `ILBackportTarget` unset to skip it. Design-time builds skip conversion. A successful build can reuse outputs after checking input and output hashes.
- The default profile checks the entire assembly. Unsupported IL, missing target APIs or stale project dependencies fail the build. Check the build log and the `*.dll.report.json` file when available. Use only outputs from a successful build.

This preview supports a subset of modern .NET. Reflection, native layouts and asynchronous behavior need application-level testing on CLR 2. Strong-named inputs are rejected by default.

## Optional desktop library profiles

Use `tools/profiles/json-net35` with the native-span desktop runtime and net462 inputs. Convert System.Text.Encodings.Web and Microsoft.Bcl.AsyncInterfaces with `enc.json`, System.Memory 4.6.3 with `memory.json`, System.IO.Pipelines with `pipe.json`, then System.Text.Json with `serializer.json`. Use version 10.0.16 except for System.Memory. Supply the converted dependencies listed in each profile. The memory profile keeps the public API and its dependencies outside the shared span, memory and binary helpers in Legacy.dll. Tests cover string and array views, multi-segment sequences, DOM access, generated metadata, reflection on a simple object, asynchronous streams and pipes. Test each application and its converters on CLR 2.

`tools/profiles/zstdsharp.net35.json` converts ZstdSharp.Port 0.8.8 from `lib/net9.0/ZstdSharp.dll` or `lib/net462/ZstdSharp.dll` for unsafe net35. The net9.0 path uses its scalar fallback. The profile opts into removing private intrinsic helpers whose direct calls disappear with hardware guards. Keep those helpers if you use them via reflection. Keep its exact method signature in `NoOptimization`. This avoids a CLR 2 x64 JIT fault during sequence encoding. The profile fails if the method changes.

`tools/profiles/markdig.net35.json` targets Markdig 1.6.0 for net462. These profiles opt into unsigned copies. Obtain the original libraries separately and preserve their license notices.

For a trusted local binary relay, add `tools/net35/ILBackport.WebSockets.dll` to the native desktop project's `ILBackportSupport` items and list `ILBackport.WebSockets` under profile `References`. This optional client accepts plain `ws://` only. Messages are unencrypted. It supports one receive and one complete binary send at a time, up to 1 MiB per message. Cancellation closes the connection. Text, TLS, authentication, proxy settings, extensions and a general close API are unavailable. Use a separate modern transport for Internet services.

## Windows Phone 7.1

The WP7 MSBuild target converts the whole class library and resolves its dependencies from the current restore. It requires safe output. No application-specific JSON profile is required. The converter reports changes to the binary interface in `OmittedMembers` and `SpanReturns`. Rebuild callers against the resulting library or convert them together.

### Packaged files and host visibility

For packaged resources, have the host open a fresh seekable stream per request. The phone SDK does not provide a desktop application directory. MSBuild infers the following file access mappings from supported calls. For manual CLI conversions without inference, these are the equivalent profile entries and an optional friend declaration.

```json
{
  "Target": "wp7",
  "Types": { "Microsoft.Win32.SafeHandles.SafeFileHandle": "ILBackport.PositionedReader" },
  "RedirectCalls": { "System.String System.AppContext::get_BaseDirectory()": "System.String ILBackport.PhonePaths::get_BaseDirectory()" },
  "InternalsVisibleTo": ["Example.PhoneHost"]
}
```

The handle mapping supports borrowing a readable, seekable FileStream for synchronous RandomAccess.Read. It locks the stream and restores its position. Keep the stream alive and synchronize other access on it. Other handle operations are unsupported. Use the directory redirect only when the input contains that call. Set `ILBackport.PhonePaths.BaseDirectory` before file-based access. An unset directory throws PlatformNotSupportedException if accessed. SDK filesystem permissions still apply.

`InternalsVisibleTo` adds friend attributes only to strict unsigned net35 or WP7 output. Specify simple assembly names and only grant access to trusted hosts. Leave the option out if the host uses public APIs.

### Build a library or a phone host

For a `net10.0` class library, use the same private package reference as above and set `<ILBackportTarget>wp7</ILBackportTarget>`. Set `WP71ReferenceAssemblies` to the SDK reference directory or pass `-p:PhoneRefs=...` to the build. The SDK is supplied separately. The example produces a verified set of assemblies under `bin/Release/ilbackport/net10.0/wp7/Scores`. Use the files listed in `references.txt` after a successful build.

A host that targets `wp71` directly can instead set the same property and private package reference in the host. Keep its SDK and platform settings and reference one modern library like this.

```xml
<ItemGroup>
  <ProjectReference Include="../Scores/Scores.csproj" ReferenceOutputAssembly="false"
                    BuildReference="false" SkipGetTargetFrameworkProperties="true" />
</ItemGroup>
```

The package builds the library under the host's intermediate directory. Only the converted copy grants the host assembly access to its internals. References propagate to consumers of the host. Use this option with a trusted host. The normal library build remains independent of the phone target.

The tool follows project references and restored runtime assets for the active framework. It uses bundled contracts for supported library versions and rejects missing or conflicting inputs. The host and library both require safe output. The converter infers supported allocation, byte-window, fixed-call and view patterns. Unverified pointer operations, escapes and unsupported APIs fail the build. The log identifies the failing conversion. When a compatibility report is available, it is saved as `failed.report.json`. Each successful conversion checks the SDK references. Cache reuse checks content hashes of inputs, tools and outputs.

Use `ILBackportProfile` for additional mappings in a complete WP7 conversion and `ILBackportSupport` for extra target DLLs. The MSBuild path rejects partial selection, omitted members and replacement exception bodies. Check the CLI section for explicit subset experiments.

### Manual CLI usage

Use `GeneratePathProperty="true"` on the private package reference and leave `ILBackportTarget` unset. The package exposes the CLI at `$(PkgILBackport_Build)/tools/net10.0/ILBackport.dll`.

Copy the DLLs from `tools/wp7` into a new output directory. Use a directory of Windows Phone 7.1 SDK reference assemblies for both reference arguments. The SDK is not included.

```powershell
dotnet "$package/tools/net10.0/ILBackport.dll" $inputDll $output $phoneRefs $phoneRefs wp7
```

Supply a JSON profile in place of `wp7` to opt into dependency mappings. Append `--infer-managed` for the same managed IL analysis used by the automatic target. The phone folder contains the array-backed compatibility runtime, restricted PNG and Zstandard decoders and unsigned subsets of SharpZipLib, StbImageSharp and StbTrueTypeSharp. These subsets do not implement the full upstream APIs. The automatic target rejects unresolved calls to those libraries. Verify application behavior on the intended runtime. Include the runtime license and the notices from `tools/wp7` when redistributing.

For WP7 and managed net35, `"LowerInlineIndexes": true` in a strict producer profile changes the binary interface of supported inline arrays. A forwarding method `Span<int> Edit()` becomes `int Edit(int index)` and `void Edit(int index, int value)`. Read-only views have only a getter. Both access the original fields with bounds checks. Compile callers against the new signatures or convert them with the producer in `References`. Converted callers can use single-assignment local views, simple indexing, lengths, empty checks and simple slices. Escaping views are rejected. See `SpanReturns` for the retained getters.

WP7 has no desktop Trace listeners. To send single-string messages to the debugger, explicitly map `System.Void System.Diagnostics.Trace::TraceError(System.String)` to `System.Void ILBackport.PhoneDiagnostics::TraceError(System.String)` in `RedirectCalls`. The same mapping is available for `TraceWarning`.

WP7 applications can opt into the bounded binary WebSocket transport by adding `ILBackport.WebSockets` to `References` and `System.Net` to `FrameworkReferences`. Compile against the phone SDK, include the transport DLL and declare the phone networking capability in your app. The adapter accepts plain `ws://` only. It rejects TLS endpoints without downgrading the connection. Network access is subject to phone and server policies.

For WP7 only, explicitly include `ILBackport.PhoneJson` in `References` to use the limited JSON adapter. It binds generated context metadata and delegates for simple objects, arrays, lists, string-keyed dictionaries, nullable values and selected primitives. It includes read-only documents, simple mutable objects, arrays and scalar nodes, and a buffered UTF-8 stream writer. It is a separate implementation, with no general reflection serializer, custom encoders, streaming reader or full System.Text.Json API. Do not reference both libraries. Compare round trips by value. Floating point formatting and escaping may differ.

The optional `markdig.wp7.json` profile converts Markdig 1.6.0 net462 as an unsigned copy. Keep the upstream notice. The link formatter accepts ASCII, common precomposed Latin-1 letters and basic CJK labels. Other hostnames can take the renderer’s invalid-host fallback. Do not use the formatter for DNS, security comparisons or general IDNA. The profile opts into opaque type keys for renderer lookup. Those values are process-local equality tokens and must never be dereferenced. Constant Form D normalization embeds canonical data from the build runtime.

Phone file calls use the SDK’s synchronous handles with queued asynchronous operations. Phone sandbox rules still apply. ProcessPath can return null. Setting thread priority requires a platform exception fallback in the original method.

Strict managed producers can opt into `ManagedStreamWindows` with exact method signatures. A verified unreferenced instance stream wrapper taking a byte by reference and a count now takes a bounded Span or ReadOnlySpan of bytes and the count. Recompile callers. `RetireAddressHelpers` requires exact signatures of unused internal pointer or pin methods and records removals in the conversion report.

### Managed scalar snapshots

For safe net35 and WP7, list the exact signatures of synchronous, read-only single-value projections in `ManagedScalarSnapshots`. The converter checks the consumption of `MemoryMarshal.AsBytes` and follows generic method arguments from converted callers, including forwarding methods in assemblies listed under `References`. Each call creates a detached byte array. Writable aliases and escaping spans are outside this contract.

Numeric primitives, Boolean, Char, integral enums, Vector2/3/4 and Matrix4x4 have built-in support. The converter generates writers on local sequential and explicit records, including private fields and nested records. Existing explicit fields may overlap if every field involved is a fixed-width integer or floating-point primitive. The writer copies each byte once, including the uncovered suffix of a partially overlapping field. For a non-generic record owned by another library, declare its full name when converting that library first. For example, a library profile can include

```json
{
  "Target": "net35",
  "AllowUnsafe": false,
  "ManagedScalarSnapshots": ["System.Boolean Checker::Check(T&)"],
  "ManagedScalarRecords": ["Header"]
}
```

Check `GeneratedScalarRecords` in each conversion report. For fixed records the converter emits explicit offsets and private nonserialized byte fields for real padding. This changes reflection-visible metadata and may affect default value equality, hashing and field-based serializers. Each generated writer checks its byte count against the target CLR size.

Sequential generic data records need value constraints. Dense instantiations keep their generic type. A padded local instantiation such as `Packet<int>` gets a distinct fixed type. `ScalarSpecializations` maps each closed name to the generated type. This changes type identity and any affected signatures. Recompile external callers against the converted output. Avoid relying on reflection, serialization by type name or open generic construction of the original type. The converter rebinds local fields, arrays, accessors, constructors and generic calls. It rejects open uses outside the template and templates with static state, interfaces, nested types or unsupported methods. Check the conversion report before exposing these records through an external ABI.

Reference fields, native addresses and overlaps involving nested records, enums, Boolean or Char fail conversion. A late-bound type without a writer throws `NotSupportedException`. A consumer compiled directly against the managed runtime can implement `ILBackport.IScalarSnapshot.WriteScalar(byte[] destination, int offset)`. Return the end offset on both calls, measure only when the array is null, and write in native byte order otherwise. The consumer is responsible for this custom byte contract.

### Shared numeric and packed record views

In a strict managed profile, select both the methods that call `MemoryMarshal.AsBytes` or `Cast` and the methods that index the projected span. Use a full method signature to select a single overload.

```json
{
  "Target": "net35",
  "AllowUnsafe": false,
  "ManagedPrimitiveViews": ["Pixels::Read", "Pixels::Swap"]
}
```

Supported elements are the signed and unsigned 8, 16, 32 and 64 bit integers, Single and Double. A view retains the original array and an absolute byte offset. Slices, overlapping copies and unaligned stores share the same bytes. The converter checks index bounds before the right hand side runs. Writes remain visible if a later operation throws. Primitive value access uses a reusable one-element buffer per thread and type when the storage has a different element type.

To include a numeric record, add its full type name to `ManagedPackedRecords` in the profile for the assembly defining it. A model library can export the record without selecting any methods. Convert it first, then list the converted library in the consuming profile's `References` and select the view methods in `ManagedPrimitiveViews`. The converter checks the imported layout and requires the generated `ILBackport.IPackedRecord` contract. Unaligned slices can span multiple original elements. Incomplete trailing bytes stay outside the view.

Records must be non-generic value types of 1 to 64 bytes with sequential or explicit layout and at least one writable field. All instance fields must be writable numeric primitives from the list above. Overlapping source fields, static constructors, reference fields, byref-like records and explicit field marshalling are rejected. The runtime checks the record size. Whole-record transfers preserve padding and floating-point bit patterns, including signaling NaNs on CLR 2 x86. Individual field reads, writes and supported local references use byte offsets.

The contract, layout and generated fields are visible through reflection. Where needed the converter fixes the offsets using explicit layout, names padding with private byte fields and adds private integer aliases for floating-point storage. These extra fields are marked nonserialized. Check reflection-based code and default value equality before opting in. Keep read-only `ManagedScalarSnapshots` separate.

The converter follows typed loads, stores, duplicates and single-definition reference locals. A forward branch may compute the value to store if every incoming path carries the same evaluated address at the same stack depth. A return of that reference, a byref call or a join of different addresses fails conversion. Check every consumer, including callbacks in other assemblies. A raw indexer or typed array request on a projected segment throws `NotSupportedException`. This mode does not provide arbitrary record reinterpretation, atomic access or a native pointer.

For array-backed profiles, `CopyCasts` and `WriteBackCasts` select methods by qualified name. Only opt in when a temporary copy is valid. Snapshots do not see subsequent mutations. Writable projections commit on normal completion of a recognized synchronous use. Do not select an escaping or concurrently accessed view or depend on partial writes after an exception. The NLayer 3.0 profile targets the net8.0 assembly, which you supply separately.

## License

MIT. The package includes `LICENSE` for ILBackport and `LICENSE.Mono.Cecil.txt` for the bundled build-time copy of Mono.Cecil 0.11.6.
