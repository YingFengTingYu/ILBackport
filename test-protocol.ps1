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
    Invoke-Checked ($classic+@('/target:library',"/out:$path\Legacy.dll")+(Get-ChildItem runtime\*.cs).FullName)
    Invoke-Checked @('build','src','-c','Release')
    Invoke-Checked @('src\bin\Release\net10.0\ILBackport.dll',"$path\source\Probe.dll",$path,$fx,$ref,'net35')
    Invoke-Checked ($classic+@('/target:exe',"/out:$path\Run.exe","/r:$path\Probe.dll","/r:$path\Legacy.dll",'tests\protocol\Run.cs'))
    & "$path\Run.exe"
    if ($LASTEXITCODE) { throw 'Protocol test failed' }
} finally { Pop-Location }
