param([string]$Flipside = "$PSScriptRoot\..\Flipside", [switch]$SkipBuild, [int]$Frames=300, [switch]$AllFinishes)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    if (!$SkipBuild) { & .\build.ps1 -Flipside $Flipside }
    if ($Frames -lt 1) {throw 'Frames must be positive'}
    $pv=Get-ChildItem "$([Environment]::GetFolderPath('ProgramFilesX86'))\Microsoft SDKs\Windows" -Recurse -Filter PEVerify.exe -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1
    if ($pv) {
        foreach($file in 'Flipside.Game.dll','WindEngine.dll','Legacy.dll','Levels.dll','Replay.exe','Flipside.exe') {
            & $pv.FullName ".\out\$file" /nologo
            if ($LASTEXITCODE) {throw "PEVerify failed on $file"}
        }
    } else { Write-Warning 'Windows SDK PEVerify not found. Skipping the optional verifier.' }
    $smoke=Join-Path $PSScriptRoot 'out\smoke'
    $process=Start-Process -FilePath "$PSScriptRoot\out\Flipside.exe" -WorkingDirectory $PSScriptRoot -ArgumentList '--smoke out\smoke' -WindowStyle Hidden -PassThru
    if (!$process.WaitForExit(60000)) { $process.Kill(); throw 'Window test timed out' }
    if ($process.ExitCode) { throw "Window test failed. See $smoke\error.txt" }
    Get-Content "$smoke\window.txt"
    function Compare-Replay([string]$Test,[string[]]$Options) {
        $reference="out\$Test-net10.txt"
        $actual="out\$Test-net35.txt"
        dotnet tests\bin\Release\net10.0\Replay.dll @Options > $reference
        if ($LASTEXITCODE) { throw "Reference replay failed ($Test)" }
        & .\out\Replay.exe @Options > $actual
        if ($LASTEXITCODE) { throw "Legacy replay failed ($Test)" }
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

