param([string]$Feed="$PSScriptRoot/out/feed")
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    $version=([xml](Get-Content build/ILBackport.Build.csproj -Raw)).Project.PropertyGroup.Version
    $root=(New-Item -Type Directory "out/primitive-views-$([guid]::NewGuid())").FullName
    "Evidence $root"
    [IO.Compression.ZipFile]::ExtractToDirectory("$Feed/ILBackport.Build.$version.nupkg","$root/pkg")
    $tool="$root/pkg/tools/net10.0/ILBackport.dll"
    $fx="$env:WINDIR/Microsoft.NET/Framework/v2.0.50727"
    $ref="$([Environment]::GetFolderPath('ProgramFilesX86'))/Reference Assemblies/Microsoft/Framework/v3.5"
    $pe="$([Environment]::GetFolderPath('ProgramFilesX86'))/Microsoft SDKs/Windows/v10.0A/bin/NETFX 4.8 Tools/PEVerify.exe"
    $csc="$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
    $flags=@($csc,'/nologo','/nostdlib','/noconfig','/optimize+','/unsafe-')
    $net10=(Get-ChildItem "$env:ProgramFiles/dotnet/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0" -Directory | Select-Object -Last 1).FullName
    $refs=@(Get-ChildItem "$net10/*.dll"|ForEach-Object { "/r:$($_.FullName)" })
    'public struct Sample { public byte Tag; public float Amount; public short Index; }'|Set-Content "$root/Models.cs"
    dotnet @flags @refs /target:library "/out:$root/Models.dll" "$root/Models.cs"
    if($LASTEXITCODE){throw 'Modern model build'}
    @'
using System;
using System.Runtime.InteropServices;
public static class Imported {
    public static string Run() {
        var samples = new Sample[2];
        var bytes = MemoryMarshal.AsBytes(new Span<Sample>(samples));
        bytes.Fill(0x35);
        var shifted = MemoryMarshal.Cast<byte, Sample>(bytes.Slice(1));
        shifted[0].Amount = 0.5f;
        shifted[0].Index++;
        if (bytes.Length != 24 || bytes[8] != 0x3f || bytes[9] != 0x36 || samples[0].Index != 0x363f)
            throw new Exception("imported layout");
        return BitConverter.ToString(bytes.ToArray());
    }
}
'@|Set-Content "$root/Imported.cs"
    'class Host { static void Main() { System.Console.WriteLine(PrimitiveViews.Run() + " " + ByteRecords.Run() + " " + MixedRecords.Run() + " " + Imported.Run()); } }'|Set-Content "$root/Host.cs"
    dotnet @flags @refs /target:library "/r:$root/Models.dll" "/out:$root/Views.dll" "$root/Imported.cs" tests/native/PrimitiveViews.cs tests/native/ByteRecords.cs tests/native/MixedRecords.cs
    if($LASTEXITCODE){throw 'Modern library build'}
    dotnet @flags @refs "/r:$root/Views.dll" "/out:$root/Host.dll" "$root/Host.cs"
    if($LASTEXITCODE){throw 'Modern host build'}
    '{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}'|Set-Content "$root/Host.runtimeconfig.json"
    $expected=dotnet "$root/Host.dll"
    if($LASTEXITCODE -or !$expected){throw 'Modern run'}
    "Expected $expected"
    $dest=(New-Item -Type Directory "$root/net35").FullName
    Copy-Item "$root/pkg/tools/net35-safe/Legacy.dll" $dest
    '{"Target":"net35","AllowUnsafe":false,"ManagedPackedRecords":["Sample"]}'|Set-Content "$root/models.json"
    dotnet $tool "$root/Models.dll" $dest $fx $ref "$root/models.json"
    if($LASTEXITCODE){throw 'Model conversion'}
    '{"Target":"net35","AllowUnsafe":false,"References":["Models"],"ManagedPrimitiveViews":["PrimitiveViews::Run","PrimitiveViews::Edit","ByteRecords::Run","ByteRecords::Paint","MixedRecords::Run","Imported::Run"],"ManagedPackedRecords":["ByteRecords/Triple","MixedRecords/Padded","MixedRecords/Tight","MixedRecords/Sparse","MixedRecords/Tail"]}'|Set-Content "$root/views.json"
    dotnet $tool "$root/Views.dll" $dest $fx $ref "$root/views.json"
    if($LASTEXITCODE){throw 'Conversion'}
    $report=Get-Content "$dest/Views.dll.report.json" -Raw|ConvertFrom-Json -AsHashtable
    if($report.AllowUnsafe -or $report.OmittedMembers.Count -or $report.ManagedPrimitiveViews.Count -ne 6 -or $report.ManagedPackedRecords.Count -ne 5 -or $report.ManagedPackedRecords[0] -ne 'ByteRecords/Triple'){throw 'Partial conversion'}
    if(Test-Path $pe){
        & $pe "$dest/Models.dll" /nologo
        if($LASTEXITCODE){throw 'Model PEVerify'}
        & $pe "$dest/Views.dll" /nologo
        if($LASTEXITCODE){throw 'PEVerify'}
    }
    foreach($arch in 'x86','x64'){
        $hostPath=if($arch -eq 'x86'){"${env:ProgramFiles(x86)}/dotnet/dotnet.exe"}else{"$env:ProgramFiles/dotnet/dotnet.exe"}
        if(Test-Path $hostPath){
            $baseline=& $hostPath "$root/Host.dll"
            if($LASTEXITCODE -or $baseline -cne $expected){throw "Modern mismatch $arch $baseline"}
        }
        'class Host { static int Main(){System.Console.Error.WriteLine("CLR {0}, pointer bytes {1}",System.Environment.Version,System.IntPtr.Size); System.Console.WriteLine(PrimitiveViews.Run() + " " + ByteRecords.Run() + " " + MixedRecords.Run() + " " + Imported.Run()); return System.Environment.Version.Major == 2 ? 0 : 4;} }' | Set-Content "$dest/Host.cs"
        dotnet @flags "/platform:$arch" "/r:$fx/mscorlib.dll" "/r:$dest/Views.dll" "/out:$dest/Host-$arch.exe" "$dest/Host.cs"
        if($LASTEXITCODE){throw "Host build $arch"}
        $actual=& "$dest/Host-$arch.exe"
        if($LASTEXITCODE -or $actual -cne $expected){throw "Unexpected $arch result $actual"}
        "PASS $arch $actual"
    }
} finally {Pop-Location}
