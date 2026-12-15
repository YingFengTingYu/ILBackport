param([string]$PhoneRefs="$PSScriptRoot/out/sdk/refs")
Push-Location $PSScriptRoot
try {
    $ErrorActionPreference='Stop'
    $dir=(New-Item -Type Directory "out/native-$([guid]::NewGuid().ToString('N'))").FullName
    $csc="$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
    $fx="$env:WINDIR\Microsoft.NET\Framework\v2.0.50727"
    $ref="$([Environment]::GetFolderPath('ProgramFilesX86'))\Reference Assemblies\Microsoft\Framework\v3.5"
    $classic=@($csc,'/nologo','/noconfig','/nostdlib','/optimize+','/langversion:12',"/r:$fx\mscorlib.dll","/r:$fx\System.dll","/r:$ref\System.Core.dll","/r:$fx\System.Xml.dll","/r:$ref\System.Xml.Linq.dll")

    $modern=(Get-ChildItem "$env:ProgramFiles/dotnet/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0" -Directory|Select-Object -Last 1).FullName
    $source=(New-Item -Type Directory -Force "$dir/source").FullName
    dotnet $csc /nologo /noconfig /nostdlib /unsafe+ /optimize+ /target:library "/r:$modern/System.Runtime.dll" "/r:$modern/System.Memory.dll" "/r:$modern/System.Runtime.InteropServices.dll" "/out:$source/Probe.dll" tests/native/Probe.cs
    if($LASTEXITCODE){throw 'fixture'}
    dotnet $csc /nologo /noconfig /nostdlib /optimize+ /target:exe "/r:$modern/System.Runtime.dll" "/r:$modern/System.Console.dll" "/r:$modern/System.Threading.dll" "/out:$source/Standard.dll" tests/native/Standard.cs
    if($LASTEXITCODE){throw 'standard fixture'}

    & ./convert.ps1 "$source/Probe.dll" "$dir/net35" net35
    $tool='src/bin/Release/net10.0/ILBackport.dll'
    # An identically named method in the application must retain its own body.
    @'
namespace System.Runtime.CompilerServices
{
    static class Unsafe
    {
        internal static bool AreSame<T>(ref T x, ref T y) => false;
        static int Main() { int x = 1; return AreSame(ref x, ref x) ? 1 : 0; }
    }
}
'@ | Set-Content "$source/Shadow.cs"
    dotnet $csc /nologo /noconfig /nostdlib /optimize+ "/r:$modern/System.Runtime.dll" "/out:$source/Shadow.exe" "$source/Shadow.cs"
    if ($LASTEXITCODE) { throw 'shadow fixture' }
    dotnet $tool "$source/Shadow.exe" "$dir/net35" $fx $ref net35
    if ($LASTEXITCODE) { throw 'shadow conversion' }
    & "$dir/net35/Shadow.exe"
    if ($LASTEXITCODE) { throw 'User-defined Unsafe.AreSame was replaced' }
    dotnet $csc /nologo /noconfig /nostdlib /unsafe+ /optimize+ "/r:$modern/System.Runtime.dll" "/r:$modern/System.Console.dll" "/out:$source/GenericRefs.exe" tests/native/GenericRefs.cs
    if ($LASTEXITCODE) { throw 'generic fixture' }
    '{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}' | Set-Content "$source/GenericRefs.runtimeconfig.json"
    dotnet "$source/GenericRefs.exe"
    if ($LASTEXITCODE) { throw 'modern generic fixture' }
    '{"Target":"net35","CheckedGenericCasts":true}' | Set-Content "$dir/checked.json"
    dotnet $tool "$source/GenericRefs.exe" "$dir/net35" $fx $ref net35 2> "$dir/strict.log"
    if (!$LASTEXITCODE -or !(Select-String -Path "$dir/net35/GenericRefs.exe.report.json" -SimpleMatch 'Unsafe::As')) {
        throw 'An open generic cast was accepted without checks'
    }
    dotnet $tool "$source/GenericRefs.exe" "$dir/net35" $fx $ref "$dir/checked.json" --allow-unsafe=false 2> "$dir/checked-safe.log"
    if (!$LASTEXITCODE -or !(Select-String -Path "$dir/checked-safe.log" -SimpleMatch 'CheckedGenericCasts requires unsafe net35')) {
        throw 'Managed mode accepted generic reinterpretation'
    }
    dotnet $tool "$source/GenericRefs.exe" "$dir/net35" $fx $ref "$dir/checked.json"
    if ($LASTEXITCODE) { throw 'generic lowering' }
    'class RunRefs { static int Main() { return System.Environment.Version.Major == 2 ? GenericRefs.Main() : 1; } }' | Set-Content "$dir/RunRefs.cs"
    foreach ($mode in 'PROHIBIT','IGNORE') {
        $xml = "Xml-$mode.exe"
        dotnet $csc /nologo /noconfig /nostdlib /optimize+ "/define:$mode" "/out:$source/$xml" `
            "/r:$modern/System.Runtime.dll" "/r:$modern/System.Xml.ReaderWriter.dll" tests/native/XmlProbe.cs
        if ($LASTEXITCODE) { throw 'XML fixture' }
        dotnet $tool "$source/$xml" "$dir/net35" $fx $ref net35
        if ($mode -eq 'IGNORE') {
            if (!$LASTEXITCODE -or !(Select-String -Path "$dir/net35/$xml.report.json" -SimpleMatch 'set_DtdProcessing')) {
                throw 'Unexpected CLR 2 mapping for DtdProcessing.Ignore'
            }
        } else {
            if ($LASTEXITCODE) { throw 'XML conversion' }
            & "$dir/net35/$xml"
            if ($LASTEXITCODE) { throw 'Expected XML DTD rejection' }
        }
    }
    Add-Type -Path "$PSScriptRoot/src/bin/Release/net10.0/Mono.Cecil.dll"
    $module = [Mono.Cecil.ModuleDefinition]::ReadModule("$dir/net35/Probe.dll")
    try {
        $probe = $module.GetType('Probe').Methods | Where-Object Name -eq Run
        $ops = $probe.Body.Instructions.OpCode.Name
        if ('localloc' -notin $ops -or 'unaligned.' -notin $ops -or !($probe.Body.Variables | Where-Object IsPinned)) {
            throw 'Native probe lost a stack allocation, unaligned access or fixed local'
        }
    } finally { $module.Dispose() }
    foreach($arch in 'x86','x64'){
        $work="$dir/net35"
        dotnet @classic /unsafe- "/platform:$arch" "/out:$work/Host-$arch.exe" "/r:$work/Probe.dll" tests/native/Host.cs
        if($LASTEXITCODE){throw 'host'}
        & "$work/Host-$arch.exe"
        if($LASTEXITCODE){throw "Failed $arch"}
        dotnet @classic /unsafe- "/platform:$arch" "/out:$work/Refs-$arch.exe" "/r:$work/GenericRefs.exe" "$dir/RunRefs.cs"
        if ($LASTEXITCODE) { throw 'generic host' }
        & "$work/Refs-$arch.exe"
        if ($LASTEXITCODE) { throw "Failed generic aliases $arch" }
    }
    # The probe must not pass via an implicit switch back to managed arrays.
    $report=Get-Content "$work/Probe.dll.report.json" -Raw|ConvertFrom-Json
    if ($report.AllowUnsafe -ne $true) { throw 'Expected native policy' }
    dotnet $tool "$source/Probe.dll" $work $fx $ref net35 --allow-unsafe=false 2> "$dir/managed.log"
    if (!$LASTEXITCODE -or !(Select-String -Path "$work/Probe.dll.report.json" -SimpleMatch "Unsafe type")) {
        throw 'Safe mode accepted a raw native buffer'
    }
    dotnet $tool "$source/Probe.dll" $work $PhoneRefs $PhoneRefs wp7 --allow-unsafe=true 2> "$dir/phone.log"
    if (!$LASTEXITCODE -or !(Select-String -Path "$dir/phone.log" -SimpleMatch "WP7 and managed-address")) {
        throw 'Unsafe phone profile was not rejected'
    }
    foreach($target in 'netstandard2.0','netstandard2.1'){
        $work="$dir/$target"
        & ./convert.ps1 "$source/Probe.dll" $work $target
        $cache = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$HOME/.nuget/packages" }
        $std = if ($target -eq 'netstandard2.0') { "$cache/netstandard.library/2.0.3/build/netstandard2.0/ref" }
               else { (Get-ChildItem "$env:ProgramFiles/dotnet/packs/NETStandard.Library.Ref/2.1.*/ref/netstandard2.1" -Directory | Select-Object -Last 1).FullName }
        $module = [Mono.Cecil.ModuleDefinition]::ReadModule("$work/Probe.dll")
        try {
            if (('System.Memory' -in $module.AssemblyReferences.Name) -ne ($target -eq 'netstandard2.0')) {
                throw "Wrong Span binding for $target"
            }
        } finally { $module.Dispose() }
        dotnet $csc /nologo /noconfig /nostdlib "/r:$std/netstandard.dll" "/r:$work/Probe.dll" "/out:$work/Host.dll" tests/native/Host.cs
        if($LASTEXITCODE){throw "Host $target"}
        '{"runtimeOptions":{"tfm":"netcoreapp3.1","framework":{"name":"Microsoft.NETCore.App","version":"3.1.0"}}}' | Set-Content "$work/Host.runtimeconfig.json"
        dotnet "$work/Host.dll"
        if($LASTEXITCODE){throw $target}
        & ./convert.ps1 "$source/Standard.dll" $work $target -TypeMap @{ 'System.Threading.CancellationTokenRegistration'='ILBackport.Registration' }
        Copy-Item "$work/Host.runtimeconfig.json" "$work/Standard.runtimeconfig.json"
        dotnet "$work/Standard.dll"
        if ($LASTEXITCODE) { throw "Standard scheduling test failed: $target ($LASTEXITCODE)" }
        "PASS $target ref struct, cancellation, unregister and Task.WaitAsync"
    }
    "PASS native spans, safe refusal and WP7 policy. Evidence $dir"
} finally { Pop-Location }
