param([string]$Flipside = "$PSScriptRoot\..\Flipside", [switch]$SkipBuild, [int]$Frames=300, [switch]$AllFinishes, [switch]$Standard)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    if (!$SkipBuild) { & .\build.ps1 -Flipside $Flipside }
    if ($Standard -and !$SkipBuild) { & .\build-standard.ps1 -Flipside $Flipside -SkipInput }
    & .\test-protocol.ps1
    & .\test-engine.ps1 -Flipside $Flipside
    & .\test-fonts.ps1
    if ($Frames -lt 1) {throw 'Frames must be positive'}
    $pv=Get-ChildItem "$([Environment]::GetFolderPath('ProgramFilesX86'))\Microsoft SDKs\Windows" -Recurse -Filter PEVerify.exe -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1
    if ($pv) {
        & $pv.FullName ".\out\protocol\Probe.dll" /nologo
        if ($LASTEXITCODE) { throw "PEVerify failed on Probe.dll" }
        & $pv.FullName ".\out\protocol\Nodes.dll" /nologo
        if ($LASTEXITCODE) { throw "PEVerify failed on Nodes.dll" }
        & $pv.FullName ".\out\protocol\Pointer.dll" /nologo
        if ($LASTEXITCODE) { throw "PEVerify failed on Pointer.dll" }
        foreach($file in 'Flipside.Game.dll','WindEngine.dll','ICSharpCode.SharpZipLib.dll','StbImageSharp.dll','ILBackport.Png.dll','ILBackport.Zstd.dll','ILBackport.Outlines.dll','StbTrueTypeSharp.dll','WindEngine.Fonts.Legacy.dll','Fonts.exe','NLayer.dll','Legacy.dll','Levels.dll','Replay.exe','Flipside.exe','WindEngine.Platforms.WinForms.dll') {
            & $pv.FullName ".\out\win35\$file" /nologo
            if ($LASTEXITCODE) {throw "PEVerify failed on $file"}
        }
    } else { Write-Warning 'Windows SDK PEVerify not found. Skipping the optional verifier.' }
    $smoke=Join-Path $PSScriptRoot 'out\smoke'
    $process=Start-Process -FilePath "$PSScriptRoot\out\win35\Flipside.exe" -WorkingDirectory $PSScriptRoot -ArgumentList '--smoke out\smoke' -WindowStyle Hidden -PassThru
    if (!$process.WaitForExit(60000)) { $process.Kill(); throw 'Window test timed out' }
    if ($process.ExitCode) { throw "Window test failed. See $smoke\error.txt" }
    Get-Content "$smoke\window.txt"
    function Compare-Replay([string]$Test,[string[]]$Options) {
        $reference="out\$Test-net10.txt"
        $actual="out\$Test-net35.txt"
        dotnet tests\bin\Release\net10.0\Replay.dll @Options > $reference
        if ($LASTEXITCODE) { throw "Reference replay failed ($Test)" }
        & .\out\win35\Replay.exe @Options > $actual
        if ($LASTEXITCODE) { throw "Legacy replay failed ($Test)" }
        if ($Standard) {
            $other="out\$Test-standard.txt"
            dotnet out\netstandard2.0\Replay.dll @Options > $other
            if ($LASTEXITCODE -or ((Get-FileHash $other).Hash -ne (Get-FileHash $reference).Hash)) { throw "Standard replay failed ($Test)" }
            Write-Host "PASS .NET Standard 2.0 ($Test)"
        }
        $a=Get-Content $reference
        $b=Get-Content $actual
        if ($a.Length -ne $b.Length) { throw "Output length differs ($Test)" }
        for($i=0;$i -lt $a.Length;$i++) {
            if ($a[$i] -cne $b[$i]) { throw "Mismatch at line $($i+1) ($Test) $($a[$i]) vs $($b[$i])" }
        }
        Write-Host "PASS $Test $($b.Length) lines. SHA256 $((Get-FileHash $actual).Hash)"
    }
    Compare-Replay 'tracks' @("$Frames",'15')
    $last=if ($AllFinishes) {'15'} else {'1'}
    Compare-Replay 'finish' @('0',$last,'1',"$Flipside\tests\Flipside.Checks\Fixtures")
    Get-Content 'out\finish-net35.txt' -Tail 1
} finally { Pop-Location }
