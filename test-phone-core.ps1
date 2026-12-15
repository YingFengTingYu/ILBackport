param([Parameter(Mandatory)][string]$Core, [string]$PhoneRefs="$PSScriptRoot/out/sdk/refs",
    [string]$Feed="$PSScriptRoot/out/feed", [string]$Assets)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    $version=([xml](Get-Content build/ILBackport.Build.csproj -Raw)).Project.PropertyGroup.Version
    $root=(New-Item -Type Directory "out/phone-core-$([guid]::NewGuid())").FullName
    "Evidence $root"
    $Core=(Resolve-Path $Core).Path
    if (!$Assets) {
        $dir=Split-Path $Core
        $Assets=@("$dir/../../../obj/WindEngine/project.assets.json","$dir/../../../obj/project.assets.json") |
            Where-Object {Test-Path -LiteralPath $_} | Select-Object -First 1
    }
    if (!$Assets) {throw 'Pass -Assets pointing to the matching project.assets.json'}
    $Assets=(Resolve-Path $Assets).Path
    $graph=Get-Content $Assets -Raw|ConvertFrom-Json -AsHashtable
    [IO.Compression.ZipFile]::ExtractToDirectory("$Feed/ILBackport.Build.$version.nupkg","$root/pkg")
    $tool="$root/pkg/tools/net10.0/ILBackport.dll"
    $dest=(New-Item -Type Directory "$root/wp7").FullName
    $modern=(New-Item -Type Directory "$root/modern").FullName
    Copy-Item $Core $modern
    foreach ($entry in $graph.targets['net10.0'].GetEnumerator()) {
        if (!$entry.Value.Contains('runtime')) { continue }
        foreach ($file in $entry.Value.runtime.Keys) {
            if ($file -notlike '*.dll') { continue }
            $package=$graph.libraries[$entry.Key].path
            $path=$graph.packageFolders.Keys|ForEach-Object {"$_/$package/$file"}|
                Where-Object {Test-Path -LiteralPath $_}|Select-Object -First 1
            if (!$path) {throw "Missing $package/$file"}
            Copy-Item -LiteralPath $path $modern
        }
    }
    $csc="$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
    $flags=@($csc,'/nologo','/nostdlib','/noconfig','/optimize+','/unsafe-')
    $net10=(Get-ChildItem "$env:ProgramFiles/dotnet/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0" -Directory | Select-Object -Last 1).FullName
    $refs=@(Get-ChildItem "$net10/*.dll"|ForEach-Object { "/r:$($_.FullName)" })
    dotnet @flags @refs /target:library "/r:$modern/WindEngine.dll" "/out:$modern/ScalarCache.dll" tests/native/ScalarCache.cs tests/native/PrimitiveViews.cs tests/native/ByteRecords.cs tests/native/MixedRecords.cs tests/native/PhoneTextures.cs tests/native/VertexViews.cs
    if ($LASTEXITCODE) {throw 'Scalar caller build'}
    # Supply a project dependency and restore graph, with no producer or caller rules.
    dotnet $tool buildwp7 "$modern/ScalarCache.dll" $Assets net10.0 $PhoneRefs $dest wp7 $Core
    if ($LASTEXITCODE) {throw 'Conversion of the full caller graph failed'}
    foreach ($name in 'WindEngine','Markdig','NLayer','ScalarCache') {
        $report=Get-Content "$dest/$name.dll.report.json" -Raw|ConvertFrom-Json -AsHashtable
        if ($report.Direct -or $report.Transitive -or $report.RejectBodies.Count -or $report.MethodRoots.Count -or $report.AllowUnsafe) {
            throw "Partial conversion of $name"
        }
        if ($name -eq 'WindEngine') {
            $expected = @(
                'System.Buffers.MemoryHandle WindEngine.IO.NativeResidentBuffer::Pin(System.Int32)',
                'System.Buffers.MemoryHandle WindEngine.IO.NativeResidentBuffer/GenerationMemory::Pin(System.Int32)',
                'System.ReadOnlySpan`1<T> WindEngine.Compatibility.BclCompat::AsReadOnlySpan(T&,System.Int32)',
                'System.Void WindEngine.IO.NativeResidentBuffer::Unpin()',
                'System.Void WindEngine.IO.NativeResidentBuffer/GenerationMemory::Unpin()',
                'WindEngine.IO.NativeResidentBuffer/BufferHandle',
                'System.Void WindEngine.Compatibility.BclCompat::Free(System.Void*)',
                'System.Void* WindEngine.Compatibility.BclCompat::Alloc(System.UIntPtr)',
                'T& modreq(System.Runtime.InteropServices.InAttribute) WindEngine.Compatibility.BclCompat::PinReadOnly(System.ReadOnlySpan`1<T>)'
            )
            if (!$report.InferManaged -or (Compare-Object $expected $report.OmittedMembers)) {throw 'Review the changed address helper replacements'}
        } elseif ($report.OmittedMembers.Count) {throw "Unexpected omissions in $name"}
    }
    $report=Get-Content "$dest/ScalarCache.dll.report.json" -Raw|ConvertFrom-Json -AsHashtable
    $special=$report.ScalarSpecializations
    $closed='System.Int32','System.Int64','ScalarCache/Padded'|ForEach-Object {'ScalarCache/Packet`1<'+$_+'>'}
    if ((Compare-Object $closed @($special.Keys)) -or @($special.Values|Sort-Object -Unique).Count -ne 3) {
        throw 'Expected three fixed Packet layouts with distinct identities'
    }
    $expected='Constants','Envelope','Packed','Packet`1','Padded','Pair`1','Sparse','Word' | ForEach-Object {"ScalarCache/$_"}
    if (Compare-Object ($expected+@($special.Values)) $report.GeneratedScalarRecords) {throw 'Unexpected scalar writers'}
    $all=(Get-ChildItem "$dest/*.dll").BaseName
    dotnet $tool verify $dest $PhoneRefs @all
    if ($LASTEXITCODE) {throw 'SDK check'}
    $copy=(New-Item -Type Directory "$root/rebound").FullName
    Copy-Item "$dest/*.dll" $copy
    & ./rebind-phone.ps1 -Out $copy -Assemblies $all -Cecil "$root/pkg/tools/net10.0/Mono.Cecil.dll"
    $pe="$([Environment]::GetFolderPath('ProgramFilesX86'))/Microsoft SDKs/Windows/v10.0A/bin/NETFX 4.8 Tools/PEVerify.exe"
    if(Test-Path $pe){
        foreach($name in 'Markdig','WindEngine','ILBackport.PhoneJson','Legacy','ScalarCache'){
            & $pe "$copy/$name.dll" /nologo *> "$copy/$name.verify.txt"
            $status=$LASTEXITCODE
            Get-Content "$copy/$name.verify.txt" -First 5
            if ($status) {throw "PEVerify $name"}
        }
    }
    dotnet @flags @refs "/r:$modern/WindEngine.dll" "/r:$modern/ScalarCache.dll" "/r:$modern/Markdig.dll" "/out:$modern/Probe.dll" tests/native/PhoneCore.cs tests/native/PhonePixels.cs
    if ($LASTEXITCODE) {throw 'Modern build'}
    '{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}'|Set-Content "$modern/Probe.runtimeconfig.json"
    dotnet "$modern/Probe.dll" "$root/base.txt" 10
    if ($LASTEXITCODE) {throw 'Modern run'}
    $fx="$env:WINDIR/Microsoft.NET/Framework/v2.0.50727"
    $ref="$([Environment]::GetFolderPath('ProgramFilesX86'))/Reference Assemblies/Microsoft/Framework/v3.5"
    foreach($arch in 'x86','x64'){
        dotnet @flags "/platform:$arch" /define:PHONE "/r:$fx/mscorlib.dll" "/r:$fx/System.dll" "/r:$ref/System.Core.dll" "/r:$copy/Legacy.dll" "/r:$copy/WindEngine.dll" "/r:$copy/ScalarCache.dll" "/r:$copy/Markdig.dll" "/out:$copy/Probe-$arch.exe" tests/native/PhoneCore.cs tests/native/PhonePixels.cs
        if ($LASTEXITCODE) {throw "CLR 2 build $arch"}
        & "$copy/Probe-$arch.exe" "$root/$arch.txt" 2
        if ($LASTEXITCODE -or (Get-FileHash "$root/base.txt").Hash -ne (Get-FileHash "$root/$arch.txt").Hash){throw "CLR 2 run $arch"}
        if ((Get-FileHash "$root/base.txt.rgba").Hash -ne (Get-FileHash "$root/$arch.txt.rgba").Hash){throw "Pixel mismatch $arch"}
        "PASS $arch PVRTC1, PVRTC2, BC1, BC3 $((Get-FileHash "$root/$arch.txt.rgba").Hash)"
        "PASS $arch Markdown, URL output, settings rollback, byte windows, matrix and scalar cache bytes including nonzero padding"
    }
    # Reject a surviving caller of a changed byte& ABI, an unchecked fixed
    # field, and a thread priority setter with no platform fallback.
    $bad=(New-Item -Type Directory "$root/negative").FullName
    Copy-Item "$dest/Legacy.dll" $bad
    Copy-Item "$dest/WindEngine.dll" $bad
    $cases=@(
        @('InvalidFriend','public struct Sample {public int Value;}', '{"Target":"wp7","InternalsVisibleTo":["Bad, Version=1.0.0.0"]}', 'Invalid or duplicate InternalsVisibleTo'),
        @('DuplicateFriend','public struct Sample {public int Value;}', '{"Target":"wp7","InternalsVisibleTo":["Host","host"]}', 'Invalid or duplicate InternalsVisibleTo'),
        @('OverlapView','using System.Runtime.InteropServices;[StructLayout(LayoutKind.Explicit)] public struct Sample {[FieldOffset(0)]public int X; [FieldOffset(3)]public short Y;}', '{"Target":"wp7","ManagedPackedRecords":["Sample"]}', 'overlapping'),
        @('BooleanView','public struct Sample {public bool A;}', '{"Target":"wp7","ManagedPackedRecords":["Sample"]}', 'writable fixed-width numeric'),
        @('MixedFieldLeak','using System;using System.Runtime.InteropServices;public struct Sample {public byte A;public int B;public static ref int Edit(Span<byte> v)=>ref MemoryMarshal.Cast<byte,Sample>(v)[0].B;}', '{"Target":"wp7","ManagedPrimitiveViews":["Sample::Edit"],"ManagedPackedRecords":["Sample"]}', 'escaping reference'),
        @('MissingExport','using System;using System.Runtime.InteropServices;using WindEngine.Graphics.Geometry;public class Sample {public static Span<byte> Edit(Span<TriangleVertices> v)=>MemoryMarshal.AsBytes(v);}', '{"Target":"wp7","References":["WindEngine"],"ManagedPrimitiveViews":["Sample::Edit"]}', 'Unsupported managed primitive'),
        @('MixedView','using System;using System.Runtime.InteropServices;public class Sample {public static byte Edit(Span<int> v,bool a,ref byte external){var b=MemoryMarshal.AsBytes(v);ref byte d=ref(a ? ref b[0] : ref external);d=17;return d++;}}', '{"Target":"wp7","ManagedPrimitiveViews":["Sample::Edit"]}', 'escaping reference'),
        @('OversizeView','using System;using System.Runtime.InteropServices;[StructLayout(LayoutKind.Sequential,Size=65)] public struct Sample {public byte A;public static Span<byte> Edit(Span<Sample> v)=>MemoryMarshal.AsBytes(v);}', '{"Target":"wp7","ManagedPrimitiveViews":["Sample::Edit"],"ManagedPackedRecords":["Sample"]}', '64 bytes'),
        @('ReadonlyView','using System;using System.Runtime.InteropServices;public struct Sample {public readonly byte A;public static Span<byte> Edit(Span<Sample> v)=>MemoryMarshal.AsBytes(v);}', '{"Target":"wp7","ManagedPrimitiveViews":["Sample::Edit"],"ManagedPackedRecords":["Sample"]}', 'writable fixed-width numeric fields'),
        @('FieldLeak','using System;using System.Runtime.InteropServices;public struct Sample {public byte A;public static ref byte Edit(Span<byte> v)=>ref MemoryMarshal.Cast<byte,Sample>(v)[0].A;}', '{"Target":"wp7","ManagedPrimitiveViews":["Sample::Edit"],"ManagedPackedRecords":["Sample"]}', 'escaping reference'),
        @('ViewReturn','using System;using System.Runtime.InteropServices; public class Sample {public static ref byte Leak(Span<int> v) => ref MemoryMarshal.AsBytes(v)[0];}', '{"Target":"wp7","ManagedPrimitiveViews":["Sample::Leak"]}', 'escaping reference'),
        @('ViewBorrow','using System;using System.Runtime.InteropServices; public class Sample {static void Borrow(ref byte b){b++;} public static void Edit(Span<int> v) => Borrow(ref MemoryMarshal.AsBytes(v)[1]);}', '{"Target":"wp7","ManagedPrimitiveViews":["Sample::Edit"]}', 'escaping reference'),
        @('ViewRecord','using System;using System.Runtime.InteropServices; public struct Sample {public int A;public static Span<byte> Edit(Span<Sample> v) => MemoryMarshal.AsBytes(v);}', '{"Target":"wp7","ManagedPrimitiveViews":["Sample::Edit"]}', 'Unsupported managed primitive'),
        @('ViewMissing','public class Sample {public static int Other()=>3;}', '{"Target":"wp7","ManagedPrimitiveViews":["Sample::Edit"]}', 'Unmatched ManagedPrimitiveViews'),
        @('Duplicate', 'using WindEngine.Graphics.Rendering; public struct Packet<T> where T:unmanaged {public byte Flag; public T Payload; public void Set(T a) => Payload=a; public void Set(int x) => Flag=(byte)x;} public static class Sample {public static bool Use(RenderConstantCache c, Packet<int> value) => c.Update(in value);}', '{"Target":"wp7","References":["WindEngine"]}', 'Ambiguous specialized method'),
        @('OpenPacket', 'using WindEngine.Graphics.Rendering; public struct Packet<T> where T:unmanaged {public byte Flag; public T Payload;} public static class Sample {public static bool Use(RenderConstantCache c, Packet<int> value) => c.Update(in value); public static Packet<U> Create<U>() where U:unmanaged => default;}', '{"Target":"wp7","References":["WindEngine"]}', 'Open use of specialized scalar'),
        @('SharedState', 'using WindEngine.Graphics.Rendering; public struct Packet<T> where T:unmanaged {public static int Count; public byte Flag; public T Payload;} public static class Sample {public static bool Use(RenderConstantCache c, Packet<int> value) => c.Update(in value);}', '{"Target":"wp7","References":["WindEngine"]}', 'static fields'),
        @('Overlap', 'using System.Runtime.InteropServices; public struct Inside { public int Value; } [StructLayout(LayoutKind.Explicit)] public struct Sample { [FieldOffset(0)] public Inside A; [FieldOffset(1)] public byte B; }','{"Target":"wp7","ManagedScalarRecords":["Sample"]}', 'overlapping fields must be numeric'),
        @('OverlapBool', 'using System.Runtime.InteropServices; [StructLayout(LayoutKind.Explicit)] public struct Sample { [FieldOffset(0)] public int A; [FieldOffset(1)] public bool B; }','{"Target":"wp7","ManagedScalarRecords":["Sample"]}', 'overlapping fields must be numeric'),
        @('Reference', 'public struct Sample { public string Name; }','{"Target":"wp7","ManagedScalarRecords":["Sample"]}', 'value type'),
        @('Auto', 'using System.Runtime.InteropServices; [StructLayout(LayoutKind.Auto)] public struct Sample { public int A; }','{"Target":"wp7","ManagedScalarRecords":["Sample"]}', 'sequential or explicit'),
        @('Address', 'public struct Sample { public System.IntPtr Ptr; }','{"Target":"wp7","ManagedScalarRecords":["Sample"]}', 'fixed-width'),
        @('Caller', 'using System; using System.IO; using System.Runtime.InteropServices; public class Sample { MemoryStream s = new(); public void Store(ref byte b,int n) { s.Read(MemoryMarshal.CreateSpan(ref b,n)); } public void Call(ref byte x) => Store(ref x,1); }', '{"Target":"wp7","ManagedStreamWindows":["System.Void Sample::Store(System.Byte&,System.Int32)"]}', 'unreferenced byte stream wrapper'),
        @('Fixed', 'public unsafe struct Sample { fixed byte f[4]; public byte Read(int x) => f[x + 1]; }', '{"Target":"wp7","LowerFixedByteBuffers":true}', 'Unproven fixed buffer index'),
        @('Priority', 'using System.Threading; public static class Sample { public static void Set(Thread t) => t.Priority=ThreadPriority.Normal; }', '{"Target":"wp7"}', 'blocked directly')
    )
    foreach($case in $cases){
        $name,$source,$profileJson,$reason=$case
        $source|Set-Content "$root/$name.cs"
        $profileJson|Set-Content "$root/$name.json"
        dotnet @flags @refs /unsafe+ /target:library "/r:$modern/WindEngine.dll" "/out:$root/$name.dll" "$root/$name.cs"
        if($LASTEXITCODE){throw "Negative input build $name"}
        dotnet $tool "$root/$name.dll" $bad $PhoneRefs $PhoneRefs "$root/$name.json" *> "$root/$name.log"
        if(!$LASTEXITCODE -or (Test-Path "$bad/$name.dll") -or !(Select-String "$root/$name.log" -Pattern $reason)){
            Get-Content "$root/$name.log"
            throw "Expected refusal for $name"
        }
        "PASS rejected $name"
    }
} finally {Pop-Location}
