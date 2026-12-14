param([string]$Directory = "$PSScriptRoot\out\editor35", [ValidateRange(1,20)][int]$Trials = 3, [switch]$Window)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$dir = (Resolve-Path -LiteralPath $Directory).Path
$fx = "$env:WINDIR\Microsoft.NET\Framework\v2.0.50727"
$ref = "$([Environment]::GetFolderPath('ProgramFilesX86'))\Reference Assemblies\Microsoft\Framework\v3.5"
$csc = "$env:ProgramFiles\dotnet\sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
Push-Location $dir
try {
    $content = Test-Path -LiteralPath 'Game.content'
    $options = @()
    if ($content) { $options += '/define:CONTENT' }
    dotnet $csc @options /nologo /noconfig /nostdlib /unsafe- /optimize+ "/r:$fx\mscorlib.dll" "/r:$fx\System.dll" "/r:desktop=$fx\System.dll" "/r:$ref\System.Core.dll" `
        /r:WindEngine.dll /r:Legacy.dll /r:EditorAssets.dll /r:WindEngine.FontSmoke.dll /out:MemoryProbe.exe "$PSScriptRoot\editor\MemoryProbe.cs"
    if ($LASTEXITCODE) { throw 'Cannot compile memory probe' }
    $source = if ($content) { 'Game.content' } else { 'wind-assets' }
    foreach ($file in (Get-ChildItem $source -File | Sort-Object Name)) {
        "$($file.Name) $((Get-FileHash $file).Hash)"
    }
    foreach ($mode in @('time')*$Trials + @('assets','sessions','inventory')) {
        "Mode $mode"
        & .\MemoryProbe.exe $mode
        if ($LASTEXITCODE) { throw "Memory probe failed in $mode" }
    }
    if ($Window) {
        foreach ($trial in 1..$Trials) {
            $proc = Start-Process -FilePath "$dir\WindEditor.exe" -WorkingDirectory $dir -ArgumentList '--smoke' -PassThru -WindowStyle Hidden
            $clock = [Diagnostics.Stopwatch]::StartNew()
            $privateBytes = $working = 0L
            try {
                while (!$proc.WaitForExit(10)) {
                    if ($clock.Elapsed.TotalSeconds -ge 60) { $proc.Kill(); throw 'Window timeout' }
                    $proc.Refresh()
                    $privateBytes = [Math]::Max($privateBytes, $proc.PrivateMemorySize64)
                    $working = [Math]::Max($working, $proc.PeakWorkingSet64)
                }
                if ($proc.ExitCode) { throw 'Window smoke test failed' }
                "window trial=$trial sampled_private_max=$privateBytes peak_working_set=$working"
            } finally { $proc.Dispose() }
        }
    }
} finally { Pop-Location }
