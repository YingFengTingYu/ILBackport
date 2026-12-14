param([switch]$SkipBuild)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (!$SkipBuild) { & "$PSScriptRoot\build.ps1" }
$bin = "$PSScriptRoot\out\win35"
# Do not launch a pre-test binary that could ignore the isolation argument.
if (![Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes("$bin\Flipside.exe")).Contains('WindowTrace')) {
    throw 'Rebuild Flipside.exe with window diagnostics before using -SkipBuild.'
}
$run = "$PSScriptRoot\out\play-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $run | Out-Null
Write-Host "Evidence $run"
if (!('WindowDrive' -as [type])) { Add-Type -Path "$PSScriptRoot\tests\protocol\WindowDrive.cs" }
function Measure-RecordPixels([string]$FileName) {
    # First time label under the level-1 button at 2x on the default 1100x800 client.
    $image = [Drawing.Bitmap]::new($FileName)
    try {
        $count = 0
        for ($y=344; $y -lt 360; $y++) {
            for ($x=124; $x -lt 288; $x++) {
                $color = $image.GetPixel($x,$y)
                if ($color.G -gt 220 -and $color.B -gt 220 -and $color.R -lt 60) { $count++ }
            }
        }
        return $count
    } finally { $image.Dispose() }
}
foreach ($phase in 'race','reload') {
    $events = "$run\$phase\events.txt"
    # The actual interactive game window must be visible and retain focus.
    $game = Start-Process -FilePath "$bin\Flipside.exe" -WorkingDirectory $bin -PassThru -WindowStyle Normal -ArgumentList "--window-test `"$run`""
    try {
        [WindowDrive]::Play($game, $events, ($phase -eq 'reload'))
        if (!$game.WaitForExit(10000) -or $game.ExitCode -ne 0) { throw "Failed normal exit from $phase" }
        Write-Host "$phase exit=$($game.ExitCode)"
    } finally {
        if (!$game.HasExited) {
            $null = $game.CloseMainWindow()
            if (!$game.WaitForExit(5000)) { $game.Kill() }
        }
        $game.Dispose()
        if (Test-Path "$run\error.txt") { Get-Content "$run\error.txt" }
    }
    $log = Get-Content -LiteralPath $events
    $log | Where-Object { $_ -match '^(CLR|image|closed)' }
    if ($log[0] -notmatch '^CLR 2\.0\.50727\.' -or !$log[0].EndsWith("save=$run\profile\records.txt") -or
        $log[-1] -notmatch '^closed ' -or (Test-Path "$run\error.txt")) { throw "Bad CLR, save location or shutdown on $phase" }
    foreach ($name in 'Flipside','Flipside.Game','WindEngine','WindEngine.Platforms.WinForms','SharpDX','SharpDX.Direct3D9','Legacy','Levels') {
        if (!($log -like "loaded $name | v2.0.50727 | $([WildcardPattern]::Escape($bin))\$name.*")) { throw "Missing CLR 2 assembly $name" }
    }
    $records = @(Get-Content "$run\profile\records.txt")
    if ($records.Count -ne 15 -or [int]$records[0] -le 0 -or @($records[1..14] -ne '0').Count) { throw 'Unexpected best times' }
    $time = $records[0]
    $ink = Measure-RecordPixels "$run\$phase\03-single.png"
    Write-Host "Track 1 record label pixels on $phase = $ink"
    if ($phase -eq 'race') {
        if ($ink -gt 50 -or !($log -match '^image .*single .*record1=0 ') -or !($log -match '^key race 121 down Up ') -or
            !($log -match '^key race 203 down Left ') -or !($log -match '^key race 424 down Right ') -or
            !($log -match '^key complete \d+ down Escape ') -or !($log -match '^state title ')) { throw 'Missing menu or driving input' }
        foreach ($shot in 'title','mode','single','race','driving','lap-1','lap-2','lap-3','complete') {
            if (!(Get-ChildItem "$run\race\*-$shot.png")) { throw "Missing D3D9 readback $shot" }
        }
        $complete = @($log -match "^image \d+-complete track=1 frame=\d+ lap=4 rank=1 time=$time score=[1-9]\d* record1=$time presents=\d+ ms=\d+$")
        if ($complete.Count -ne 1) { throw 'Win, score and persisted time must agree' }
        $savedHash = (Get-FileHash "$run\profile\records.txt").Hash
    } else {
        if ($ink -lt 300 -or !($log -match "^image \d+-single .*record1=$time ") -or
            (Get-FileHash "$run\profile\records.txt").Hash -ne $savedHash) { throw 'Restart did not recover the isolated time' }
    }
}
$files = @(Get-Content "$run\race\events.txt" | ForEach-Object { if ($_ -match '^loaded .+ \| (.+)$') { $Matches[1] } })
Get-FileHash -LiteralPath ($files + @("$bin\Flipside.content","$bin\levels\01.xml")) |
    ForEach-Object { "$($_.Hash)  $($_.Path)" } | Set-Content "$run\sha256.txt"
"PASS WinForms / D3D9 solo, isolated save and second launch in $run"
