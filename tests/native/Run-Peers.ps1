param([Parameter(Mandatory)][string]$Desktop, [Parameter(Mandatory)][string]$Modern, [string]$Inputs, [switch]$Lobby)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$results = (New-Item -Type Directory "$Desktop/relay-$([guid]::NewGuid())").FullName
"Relay evidence $results"
$server = "$Modern/bin/Flipside.Server/release/Flipside.Server.exe"
$peer = "$Modern/bin/Flipside.Peer.Checks/release/Flipside.Peer.Checks.exe"
$relay = Start-Process -FilePath $server -WindowStyle Hidden -WorkingDirectory $results -PassThru -ArgumentList '--urls','http://127.0.0.1:0' -RedirectStandardOutput "$results/server.log" -RedirectStandardError "$results/server.err"
try {
    $url = $null
    foreach ($i in 1..100) {
        if ($relay.HasExited) { throw (Get-Content "$results/server.err" -Raw) }
        if ((Get-Content "$results/server.log" -Raw) -match 'http://127\.0\.0\.1:(\d+)') {
            $url = "ws://127.0.0.1:$($Matches[1])/race"
            break
        }
        Start-Sleep -Milliseconds 100
    }
    if (!$url) { throw "Relay did not start" }
    if ($Lobby) {
        $children = @()
        function Wait-LobbyFile([string]$File) {
            $until = [DateTime]::UtcNow.AddSeconds(60)
            while (!(Test-Path $File)) {
                if ([DateTime]::UtcNow -gt $until -or ($children | Where-Object HasExited)) {
                    Get-Content "$results/*/*.log","$results/*/*.err" -Tail 15
                    throw "Window did not reach $File"
                }
                Start-Sleep -Milliseconds 100
            }
        }
        try {
            foreach ($side in 'host','join') {
                $arch = if ($side -eq 'host') { 'x64' } else { 'x86' }
                $dir = (New-Item -Type Directory "$results/$side").FullName
                $options = @(('"' + $dir + '"'),$side,$url)
                $children += Start-Process -FilePath "$Desktop/play-$arch.exe" -WindowStyle Hidden -WorkingDirectory $results -PassThru -ArgumentList $options -RedirectStandardOutput "$dir/game.log" -RedirectStandardError "$dir/game.err"
                if ($side -eq 'host') { Wait-LobbyFile "$dir/waiting" }
            }
            foreach ($side in 'host','join') { Wait-LobbyFile "$results/$side/racing" }
            Set-Content "$results/release" 'done'
            foreach ($child in $children) {
                if (!$child.WaitForExit(10000) -or $child.ExitCode) {
                    Get-Content "$results/*/game.err"
                    throw 'Online window shutdown failed'
                }
            }
            Get-Content "$results/*/game.log" -Tail 5
            $left = @{}
            foreach ($line in Get-Content "$results/host/racing") {
                $tick, $checksum = $line.Split(' ')
                $left[$tick] = $checksum
            }
            $checked = 0
            foreach ($line in Get-Content "$results/join/racing") {
                $tick, $checksum = $line.Split(' ')
                if (!$left.ContainsKey($tick)) { continue }
                if ($left[$tick] -ne $checksum) { throw "Game states differ at tick $tick" }
                $checked++
            }
            if ($checked -lt 5) { throw 'Too few shared simulation frames' }
            "PASS $checked common state checksums"
            "PASS lobby entry, room creation, joining and online race"
        } finally {
            foreach ($child in $children) { if (!$child.HasExited) { $child.Kill(); $child.WaitForExit() } }
        }
        return
    }
    foreach ($pair in 'x86-modern','modern-x64','x64-x86') {
        $room = "test-$pair"
        $children = @()
        $sides = $pair.Split('-')
        try {
            foreach ($i in 0,1) {
                $side = $sides[$i]
                $path = if ($side -eq 'modern') { $peer } else { "$Desktop/peer-$side.exe" }
                $role = if (!$i) { 'host' } else { 'join' }
                $log = "$results/$pair-$side"
                $options = @($url, $room, $role)
                if ($Inputs -and $pair -eq 'x64-x86') { $options += ('"' + $Inputs + '"') }
                $children += Start-Process -FilePath $path -WindowStyle Hidden -WorkingDirectory $results -ArgumentList $options -PassThru -RedirectStandardOutput "$log.log" -RedirectStandardError "$log.err"
                if (!$i) { Start-Sleep -Milliseconds 1500 }
            }
            $until = [DateTime]::UtcNow.AddSeconds($(if($Inputs) { 240 } else { 40 }))
            while (($children | Where-Object { !$_.HasExited }) -and [DateTime]::UtcNow -lt $until) {
                if ($children | Where-Object { $_.HasExited -and $_.ExitCode -ne 0 }) { break }
                Start-Sleep -Milliseconds 200
            }
            if ($children | Where-Object { !$_.HasExited -or $_.ExitCode -ne 0 }) {
                Get-Content "$results/$pair-*.err"
                throw "Relay failure $pair"
            }
            $a = @(Get-Content "$results/$pair-$($sides[0]).log" | Where-Object { $_ -match '^(PASS )?\d+ [A-F0-9]{8}$' })
            $b = @(Get-Content "$results/$pair-$($sides[1]).log" | Where-Object { $_ -match '^(PASS )?\d+ [A-F0-9]{8}$' })
            if ($a.Count -lt 2 -or $a[-1] -notmatch '^PASS ' -or ($a -join ',') -ne ($b -join ',')) { throw "Peer mismatch $pair" }
            "$pair $($a.Count) checks $($a[-1])"
        } finally {
            foreach ($child in $children) { if (!$child.HasExited) { $child.Kill(); $child.WaitForExit() } }
        }
    }
} finally {
    if (!$relay.HasExited) { $relay.Kill(); $relay.WaitForExit() }
}
