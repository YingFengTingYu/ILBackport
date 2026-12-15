param([Parameter(Mandatory)][string]$PhoneRuntime, [string]$PhoneRefs="$PSScriptRoot/out/sdk/refs")
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$root=(New-Item -ItemType Directory "$PSScriptRoot/out/discovery-$([guid]::NewGuid())").FullName
"Evidence $root"
$out=(New-Item -ItemType Directory "$root/phone").FullName
Copy-Item "$PhoneRuntime/Legacy.dll" $out
$tool="$PSScriptRoot/src/bin/Release/net10.0/ILBackport.dll"
$csc="$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
$modern=(Get-ChildItem "$env:ProgramFiles/dotnet/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0" -Directory | Select-Object -Last 1).FullName
$refs=Get-ChildItem "$modern/*.dll"|ForEach-Object {"/r:$($_.FullName)"}
$flags=@($csc,'/nologo','/noconfig','/nostdlib','/optimize+')
dotnet build "$PSScriptRoot/src" -c Release
if ($LASTEXITCODE) {throw 'compiler build'}
foreach($mode in 'SIDE_EFFECT','ESCAPE','WRITTEN','RETURNED','INDIRECT','MUTATE','Probe') {
    dotnet @flags @refs /unsafe+ "/define:$mode" "/out:$root/$mode.dll" "$PSScriptRoot/tests/native/DetectedStorage.cs" "$PSScriptRoot/tests/native/DetectedViews.cs" "$PSScriptRoot/tests/native/ScalarLibrary.cs"
    if ($LASTEXITCODE) {throw 'fixture'}
    if ($mode -eq 'Probe') {
        '{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}'|Set-Content "$root/Probe.runtimeconfig.json"
        dotnet "$root/Probe.dll"
        if ($LASTEXITCODE) {throw 'baseline'}
    }
    dotnet $tool "$root/$mode.dll" $out $PhoneRefs $PhoneRefs wp7 --infer-managed *> "$root/$mode.log"
    $rc=$LASTEXITCODE
    Get-Content "$root/$mode.log"
    if ($mode -ne 'Probe') {
        if (!$rc -or (Test-Path "$out/$mode.dll")) {throw "Expected rejection of $mode"}
        if ($mode -eq 'SIDE_EFFECT' -and !(Select-String 'release or side effects' "$root/$mode.log")) {throw 'wrong cleanup error'}
        if ($mode -eq 'ESCAPE' -and !(Select-String 'CreateSpan' "$out/$mode.dll.report.json")) {throw 'wrong escape error'}
        if ($mode -eq 'WRITTEN' -and !(Select-String 'stored alias' "$root/$mode.log")) {throw 'wrong grouped write error'}
        if ($mode -eq 'RETURNED' -and !(Select-String 'returned alias' "$root/$mode.log")) {throw 'wrong grouped escape error'}
        if ($mode -eq 'INDIRECT' -and !(Select-String 'open delegate' "$root/$mode.log")) {throw 'wrong callback error'}
        if ($mode -eq 'MUTATE' -and !(Select-String 'source alias' "$root/$mode.log")) {throw 'wrong alias error'}
        continue
    }
    if ($rc) {throw 'automatic conversion'}
}
$report=Get-Content "$out/Probe.dll.report.json" -Raw|ConvertFrom-Json -AsHashtable
if (!$report.InferManaged -or $report.ArrayBuffers.Region -ne 'storage' -or
    $report.ManagedStreamWindows.Count -ne 2 -or $report.ManagedScalarSnapshots.Count -ne 1 -or
    $report.ManagedPackedRecords -notcontains 'Texel' -or $report.SnapshotSites.Count -eq 0 -or
    $report.ProjectionSites.Count -lt 2) {throw 'discovery report'}
dotnet $tool verify $out $PhoneRefs Legacy Probe
if ($LASTEXITCODE) {throw 'verify'}
$copy=(New-Item -ItemType Directory "$root/rebound").FullName
Copy-Item "$out/*.dll" $copy
& "$PSScriptRoot/rebind-phone.ps1" -Out $copy -Assemblies @('Legacy','Probe') -Cecil "$PSScriptRoot/src/bin/Release/net10.0/Mono.Cecil.dll"
@'
using System;
using System.IO;
class Host {
    static int Main() {
        if (Environment.Version.Major != 2 || StorageProbe.Main() != 0) return 10;
        var buffer = new byte[] { 1, 2, 3, 4 };
        var stream = new MemoryStream();
        var packet = new Packet(stream);
        packet.Send(new ReadOnlySpan<byte>(buffer, 1, 3), 2);
        stream.Position = 0;
        packet.Fill(new Span<byte>(buffer, 0, 3), 2);
        if (buffer[0] != 2 || buffer[1] != 3 || stream.Length != 2) return 11;
        try { packet.Fill(new Span<byte>(buffer), 5); return 12; }
        catch (ArgumentOutOfRangeException) {}
        return 0;
    }
}
'@|Set-Content "$root/Host.cs"
foreach ($arch in 'x86','x64') {
    dotnet @flags /unsafe- "/platform:$arch" "/r:$env:WINDIR/Microsoft.NET/Framework/v2.0.50727/mscorlib.dll" "/r:$copy/Legacy.dll" "/r:$copy/Probe.dll" "/out:$copy/$arch.exe" "$root/Host.cs"
    if ($LASTEXITCODE) {throw "compile $arch"}
    & "$copy/$arch.exe"
    if ($LASTEXITCODE) {throw "execution $arch status $LASTEXITCODE"}
    "PASS bounded stream windows on rebound CLR 2 $arch"
}
