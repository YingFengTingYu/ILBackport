param([string]$Feed="$PSScriptRoot/out/feed", [string]$PhoneRefs="$PSScriptRoot/out/sdk/refs")
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$version=([xml](Get-Content "$PSScriptRoot/build/ILBackport.Build.csproj" -Raw)).Project.PropertyGroup.Version
$root=(New-Item -ItemType Directory "$PSScriptRoot/out/phone project $([guid]::NewGuid())").FullName
"Evidence $root"
$oldSdk=$env:WP71ReferenceAssemblies
$env:WP71ReferenceAssemblies=(Resolve-Path $PhoneRefs).Path
try {
    $lib=(New-Item -ItemType Directory "$root/BufferLab").FullName
    $child=(New-Item -ItemType Directory "$root/Counter").FullName
    # Exercise a transitive package whose ID and assembly name differ.
    $package=(New-Item -ItemType Directory "$root/Bounds").FullName
    @'
<Project Sdk="Microsoft.NET.Sdk">
    <PropertyGroup>
        <TargetFramework>net10.0</TargetFramework>
        <PackageId>Fixture.Numerics</PackageId>
        <Version>1.2.3</Version>
    </PropertyGroup>
</Project>
'@ | Set-Content "$package/Bounds.csproj"
    'public static class Bounds { public static int Limit(int i) => System.Math.Clamp(i, 0, 20); }' |
        Set-Content "$package/Bounds.cs"
    dotnet pack $package --source $Feed -p:NuGetAudit=false -c Release -o "$root/local"
    if ($LASTEXITCODE) {throw 'fixture package'}
    @'
<Project Sdk="Microsoft.NET.Sdk">
    <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
    <ItemGroup><PackageReference Include="Fixture.Numerics" Version="[1.2.3]" /></ItemGroup>
</Project>
'@ | Set-Content "$child/Counter.csproj"
    'public class Counter { public static int Next(int i) => i + 1; }' | Set-Content "$child/Counter.cs"
    @'
using System;
public struct Pixel { public byte R, G, B, A; }
public sealed class Inspector
{
    public int Limit(int value) => Bounds.Limit(value);
    public bool Test(ReadOnlySpan<byte> input) => input.Length == 4;
    public bool UnsafeConsumer(ReadOnlySpan<byte> input) => input[0] == 0;
}
'@ | Set-Content "$child/Pixel.cs"
    @"
<Project Sdk="Microsoft.NET.Sdk">
    <PropertyGroup>
        <TargetFramework>net10.0</TargetFramework>
        <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
        <ILBackportTarget>wp7</ILBackportTarget>
    </PropertyGroup>
    <ItemGroup>
        <PackageReference Include="ILBackport.Build" Version="[$version]" PrivateAssets="all" />
        <ProjectReference Include="../Counter/Counter.csproj" />
    </ItemGroup>
</Project>
"@ | Set-Content "$lib/BufferLab.csproj"
    Copy-Item "$PSScriptRoot/tests/native/DetectedStorage.cs","$PSScriptRoot/tests/native/DetectedViews.cs","$PSScriptRoot/tests/native/ScalarLibrary.cs" $lib
    @'
using System;
using System.Runtime.InteropServices;
public static class Count
{
    public static int Start() => Counter.Next(4);
    public static bool Show(Inspector inspector, Span<Pixel> pixels)
    {
        var bytes = MemoryMarshal.AsBytes(pixels);
        try { return inspector.Test(bytes); }
        catch (InvalidOperationException)
        {
#if INDIRECT_READ
            return inspector.UnsafeConsumer(bytes);
#else
            return bytes.Length == 0;
#endif
        }
    }
}
'@ | Set-Content "$lib/Count.cs"
    dotnet restore $lib --source $Feed --source "$root/local" --packages "$root/packages" -p:NuGetAudit=false
    if ($LASTEXITCODE) {throw 'restore'}
    $out="$lib/bin/Release/ilbackport/net10.0/wp7/BufferLab"
    $tool="$root/packages/ilbackport.build/$version/tools/net10.0/ILBackport.dll"
    function Test-PhoneBuild([string]$Name,[string]$Expected,[string[]]$Options=@(),[switch]$Fail) {
        $log="$root/$Name.log"
        dotnet build $lib --no-restore -c Release @Options *> $log
        if (($LASTEXITCODE -ne 0) -ne $Fail.IsPresent -or ($Expected -and !(Select-String -Path $log -Pattern $Expected -SimpleMatch))) {
            Get-Content $log -Tail 18
            throw "Unexpected build outcome for $Name"
        }
        "PASS $Name"
    }
    Test-PhoneBuild baseline '' @('-p:ILBackportTarget=')
    $modern="$lib/bin/Release/net10.0/BufferLab.dll"
    $hash=(Get-FileHash $modern).Hash
    Test-PhoneBuild design '' @('-p:DesignTimeBuild=true')
    if (Test-Path "$out/build.json") {throw 'unexpected design-time conversion'}
    Test-PhoneBuild clean 'converted WP7'
    if ($hash -ne (Get-FileHash $modern).Hash -or (Compare-Object (Get-Content "$out/references.txt") @('BufferLab.dll','Counter.dll','Bounds.dll','Legacy.dll'))) {throw 'unexpected closure'}
    $report=Get-Content "$out/BufferLab.dll.report.json" -Raw|ConvertFrom-Json -AsHashtable
    if (!$report.InferManaged -or $report.ArrayBuffers.Region -ne 'storage' -or $report.Blocked.Count) {throw 'missing discovery report'}
    Test-PhoneBuild incremental 'cached WP7'
    # Feed deliberately invalid restore data to the same entry point without
    # changing the actual SDK-generated file or invoking NuGet to repair it.
    foreach ($case in 'missing','ambiguous','identity') {
        $graph=Get-Content "$lib/obj/project.assets.json" -Raw|ConvertFrom-Json -AsHashtable
        $packages=$graph.targets['net10.0']
        $id='Fixture.Numerics/1.2.3'
        $expected='Missing or ambiguous WP7 input in restore: Bounds'
        if ($case -eq 'missing') { $packages.Remove($id) }
        if ($case -eq 'ambiguous') {
            $packages['Duplicate/1.2.3']=$packages[$id]
            $graph.libraries['Duplicate/1.2.3']=$graph.libraries[$id]
        }
        if ($case -eq 'identity') {
            $wrong=New-Item -ItemType Directory "$root/packages/wrong/lib/net10.0"
            Copy-Item -LiteralPath $modern -Destination "$($wrong.FullName)/Bounds.dll"
            $graph.libraries[$id].path='wrong'
            $expected='Wrong dependency identity for Bounds'
        }
        $graph | ConvertTo-Json -Depth 64 | Set-Content "$root/$case.json"
        dotnet $tool buildwp7 $modern "$root/$case.json" net10.0 $env:WP71ReferenceAssemblies "$root/$case" wp7 "$lib/bin/Release/net10.0/Counter.dll" *> "$root/$case.log"
        if (!$LASTEXITCODE -or (Test-Path "$root/$case/references.txt") -or
            !(Select-String -Path "$root/$case.log" -Pattern $expected -SimpleMatch)) {throw "Expected $case dependency failure"}
        "PASS $case"
    }
    $contract=Get-Content "$out/Counter.dll.report.json" -Raw|ConvertFrom-Json -AsHashtable
    if ($contract.ManagedPackedRecords -notcontains 'Pixel') {throw 'missing projected record across assemblies'}
    Test-PhoneBuild opaque 'indirect or redirected call' @('-p:DefineConstants=INDIRECT_READ') -Fail
    Test-PhoneBuild restored 'converted WP7'
    # The tool and runtime are installed in this fixture's private restore.
    Add-Content -LiteralPath "$(Split-Path $tool)/ILBackport.runtimeconfig.json" -Value ' '
    Test-PhoneBuild tool 'converted WP7'
    Test-PhoneBuild toolCache 'cached WP7'
    function Get-CounterBody {
        $module=[Mono.Cecil.ModuleDefinition]::ReadModule("$out/Counter.dll")
        try {return ($module.GetType('Counter').Methods|Where-Object Name -eq 'Next').Body.Instructions.OpCode.Name -join ','}
        finally {$module.Dispose()}
    }
    Add-Type -Path "$(Split-Path $tool)/Mono.Cecil.dll"
    Set-Content "$out/Counter.dll" 'bad bytes'
    Test-PhoneBuild damaged 'converted WP7'
    if ((Get-CounterBody) -notmatch 'ldc\.i4\.1') {throw 'dependency repair'}
    'public class Counter { public static int Next(int i) => i + 2; }'|Set-Content "$child/Counter.cs"
    Test-PhoneBuild dependency 'converted WP7'
    if ((Get-CounterBody) -notmatch 'ldc\.i4\.2') {throw 'stale project'}
    '{"Target":"wp7"}' | Set-Content "$root/override.json"
    $option=@("-p:ILBackportProfile=$root/override.json")
    Test-PhoneBuild override 'converted WP7' $option
    Test-PhoneBuild again 'cached WP7' $option
    '{"Target":"wp7","InternalsVisibleTo":["Host"]}' | Set-Content "$root/override.json"
    Test-PhoneBuild profile 'converted WP7' $option
    '{"Target":"wp7","CompatibleOnly":true}' | Set-Content "$root/override.json"
    Test-PhoneBuild partial 'complete safe WP7' $option -Fail
    if ((Test-Path "$out/build.json") -or (Test-Path "$out/references.txt") -or (Test-Path "$out/BufferLab.dll")) {throw 'published stale output'}
    Test-PhoneBuild unsafe 'requires safe IL' @('-p:ILBackportAllowUnsafe=true') -Fail
    Test-PhoneBuild badsdk 'Expected Windows Phone' @("-p:PhoneRefs=$env:WINDIR/Microsoft.NET/Framework/v2.0.50727") -Fail
    Test-PhoneBuild repaired 'converted WP7'
    Test-PhoneBuild escape 'failed.report.json' @('-p:DefineConstants=ESCAPE') -Fail
    if (!(Select-String -Path "$out/failed.report.json" -Pattern 'CreateSpan') -or
        (Test-Path "$out/references.txt") -or (Test-Path "$out/BufferLab.dll")) {throw 'missing error or stale assembly'}
    Test-PhoneBuild retry 'converted WP7'
    Remove-Item -LiteralPath "$lib/Count.cs"
    Test-PhoneBuild unused 'converted WP7'
    if ((Test-Path "$out/Counter.dll") -or (Test-Path "$out/Bounds.dll") -or (Test-Path "$out/failed.report.json")) {throw 'stale dependency or diagnostic'}
    dotnet $tool verify $out $env:WP71ReferenceAssemblies Legacy BufferLab
    if ($LASTEXITCODE) {throw 'phone verification'}
} finally { $env:WP71ReferenceAssemblies=$oldSdk }
