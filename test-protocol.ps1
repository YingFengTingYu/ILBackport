$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    function Invoke-Checked([string[]]$Arguments) {
        & dotnet @Arguments
        if ($LASTEXITCODE) { throw "dotnet failed (exit $LASTEXITCODE)" }
    }
    $path=Join-Path $PSScriptRoot 'out\protocol'
    New-Item -Type Directory -Path "$path\source" -Force | Out-Null
    $fx="$env:WINDIR\Microsoft.NET\Framework\v2.0.50727"
    $ref="$([Environment]::GetFolderPath('ProgramFilesX86'))\Reference Assemblies\Microsoft\Framework\v3.5"
    $sdk="$env:ProgramFiles\dotnet"
    $csc="$sdk\sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
    $modern=(Get-ChildItem "$sdk\packs\Microsoft.NETCore.App.Ref\10.*\ref\net10.0" -Directory | Select-Object -Last 1).FullName
    $common=@($csc,'/nologo','/noconfig','/nostdlib','/unsafe-','/optimize+','/langversion:12')
    $classic=$common+@("/r:$fx\mscorlib.dll","/r:$fx\System.dll","/r:$ref\System.Core.dll","/r:$fx\System.Xml.dll","/r:$ref\System.Xml.Linq.dll")
    Invoke-Checked ($common+@("/r:$modern\System.Runtime.dll","/r:$modern\System.Memory.dll",'/target:library',"/out:$path\source\Probe.dll",'tests\protocol\Probe.cs'))
    $redirect = @{
        'System.Int32 Probe::Pick(System.Int32,System.Int32,System.Int32)' = 'System.Int32 ILBackport.Library::Clamp(System.Int32,System.Int32,System.Int32)'
    }
    .\convert.ps1 "$path\source\Probe.dll" $path net35 -AllowUnsafe:$false -RedirectCalls $redirect -OmitMembers @{ Probe = @('Excluded') }
    # Only the .NET 10 input fixtures use unsafe. The output and runner are verified on CLR 2.
    $compiler='src\bin\Release\net10.0\ILBackport.dll'
    $bad = Get-Content "$path\Probe.dll.profile.json" -Raw | ConvertFrom-Json -AsHashtable
    $bad.RedirectCalls['System.Int32 Probe::Pick(System.Int32,System.Int32,System.Int32)'] = 'System.Single ILBackport.Library::Clamp(System.Single,System.Single,System.Single)'
    $bad | ConvertTo-Json -Depth 8 | Set-Content "$path\bad-redirect.json"
    $before = (Get-FileHash "$path\Probe.dll").Hash
    dotnet $compiler "$path\source\Probe.dll" $path $fx $ref "$path\bad-redirect.json" 2> "$path\bad-redirect.log"
    if ($LASTEXITCODE -ne 1 -or !(Select-String -Path "$path\bad-redirect.log" -SimpleMatch 'Invalid static redirection') -or
        (Get-FileHash "$path\Probe.dll").Hash -ne $before) {
        throw 'Expected rejection of an incompatible redirection without overwriting the existing DLL'
    }
    foreach ($fixture in 'Pointer','Escape','Nodes') {
        Invoke-Checked ($common+@('/unsafe+',"/r:$modern\System.Runtime.dll","/r:$modern\System.Runtime.InteropServices.dll",'/target:library',"/out:$path\source\$fixture.dll","tests\protocol\$fixture.cs"))
    }
    .\convert.ps1 "$path\source\Nodes.dll" $path net35 -PointerSubset tests/protocol/nodes.json
    Invoke-Checked ($classic+@('/target:exe',"/out:$path\RunNodes.exe","/r:$path\Nodes.dll","/r:$path\Legacy.dll",'tests\protocol\RunNodes.cs'))
    & "$path\RunNodes.exe"
    if ($LASTEXITCODE) { throw 'Structure pointer test failed' }
    $escape = @{ Target = 'net35'; PointerSubset = @{ Roots = @('Nodes::Escape') } }
    $escape | ConvertTo-Json -Depth 6 | Set-Content "$path\nodes-escape.json"
    $before = (Get-FileHash "$path\Nodes.dll").Hash
    dotnet $compiler "$path\source\Nodes.dll" $path $fx $ref "$path\nodes-escape.json" 2> "$path\nodes-escape.log"
    if ($LASTEXITCODE -ne 1 -or !(Select-String -Path "$path\nodes-escape.log" -SimpleMatch 'found Address') -or
        (Get-FileHash "$path\Nodes.dll").Hash -ne $before) { throw 'Expected pointer-to-integer rejection' }
    Invoke-Checked @($compiler,"$path\source\Pointer.dll",$path,$fx,$ref,'net35','--allow-unsafe=false')
    Invoke-Checked ($classic+@('/target:exe',"/out:$path\RunPointer.exe","/r:$path\Pointer.dll","/r:$path\Legacy.dll",'tests\protocol\RunPointer.cs'))
    & "$path\RunPointer.exe"
    if ($LASTEXITCODE) { throw 'Pointer test failed' }
    $escape.PointerSubset.Roots = @('Nodes::LeakWord')
    $escape | ConvertTo-Json -Depth 6 | Set-Content "$path\nodes-leak.json"
    dotnet $compiler "$path\source\Nodes.dll" $path $fx $ref "$path\nodes-leak.json" 2> "$path\nodes-leak.log"
    if ($LASTEXITCODE -ne 1 -or !(Select-String -Path "$path\nodes-leak.log" -SimpleMatch 'Expected Address, found Reference') -or
        (Get-FileHash "$path\Nodes.dll").Hash -ne $before) { throw 'Expected rejection of an escaping word buffer' }
    dotnet $compiler "$path\source\Escape.dll" $path $fx $ref net35 --allow-unsafe=false 2> "$path\escape.log"
    if ($LASTEXITCODE -ne 1 -or !(Select-String -Path "$path\Escape.dll.report.json" -SimpleMatch 'Unsafe type')) {
        throw 'Expected rejection of a raw address escape'
    }
    Invoke-Checked ($classic+@('/target:exe',"/out:$path\Run.exe","/r:$path\Probe.dll","/r:$path\Legacy.dll",'tests\protocol\Run.cs'))
    & "$path\Run.exe"
    if ($LASTEXITCODE) { throw 'Protocol test failed' }
} finally { Pop-Location }
