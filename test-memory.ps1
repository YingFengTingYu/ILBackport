param([string]$Directory = "$PSScriptRoot\out\editor35", [ValidateRange(1,20)][int]$Trials = 3)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$dir = (Resolve-Path -LiteralPath $Directory).Path
$fx = "$env:WINDIR\Microsoft.NET\Framework\v2.0.50727"
$ref = "$([Environment]::GetFolderPath('ProgramFilesX86'))\Reference Assemblies\Microsoft\Framework\v3.5"
$csc = "$env:ProgramFiles\dotnet\sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
Push-Location $dir
try {
    dotnet $csc /nologo /noconfig /nostdlib /unsafe- /optimize+ "/r:$fx\mscorlib.dll" "/r:$fx\System.dll" "/r:desktop=$fx\System.dll" "/r:$ref\System.Core.dll" `
        /r:WindEngine.dll /r:Legacy.dll /r:EditorAssets.dll /r:WindEngine.FontSmoke.dll /out:MemoryProbe.exe "$PSScriptRoot\editor\MemoryProbe.cs"
    if ($LASTEXITCODE) { throw 'Cannot compile memory probe' }
    foreach ($file in (Get-ChildItem 'wind-assets' -File | Sort-Object Name)) {
        "$($file.Name) $((Get-FileHash $file).Hash)"
    }
    foreach ($mode in @('time')*$Trials + @('assets','sessions','inventory')) {
        "Mode $mode"
        & .\MemoryProbe.exe $mode
        if ($LASTEXITCODE) { throw "Memory probe failed in $mode" }
    }
} finally { Pop-Location }
