[CmdletBinding()]
param(
    [string]$Flipside="$PSScriptRoot/../Flipside",
    [string]$WindEngine="$PSScriptRoot/../WindEngine",
    [string]$EngineVersion='0.1.0-dev.90',
    [ValidateSet('Build','Title','Race','Online')][string]$Window='Race',
    [string]$GameArtifacts,
    [switch]$Relay
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    function Invoke-LegacyBuild([string[]]$Arguments) {
        dotnet @Arguments
        if ($LASTEXITCODE) { throw "dotnet failed $Arguments" }
    }
    $root = (New-Item -Type Directory "out/host-$([guid]::NewGuid())").FullName
    "Evidence $root"
    $project = 'WindEngine.Platforms.Windows.Legacy'
    $build = @('build','-c','Release','-p:NuGetAudit=false')
    Invoke-LegacyBuild ($build + @("$WindEngine/src/platforms/$project",'--artifacts-path',"$root/host"))
    $platform = "$root/host/bin/$project/release"
    # Use the exact converter that emitted the libraries copied by the platform build.
    $closure = "$WindEngine/artifacts/windows-legacy/bin/WindEngine.Graphics.Direct3D9/ilbackport/release/net35/WindEngine.Graphics.Direct3D9"
    $stamp = Get-Content "$closure/build.json" -Raw | ConvertFrom-Json -AsHashtable
    $tools = @($stamp.Inputs.Keys | Where-Object { (Split-Path $_ -Leaf) -eq 'ILBackport.dll' })
    if ($tools.Count -ne 1 -or (Get-FileHash $tools[0]).Hash -ne $stamp.Tool) { throw "Missing matching build tool" }
    $tool = $tools[0]
    foreach ($dll in ($stamp.Outputs.Keys -like '*.dll')) {
        if ((Get-FileHash "$platform/$dll").Hash -ne $stamp.Outputs[$dll]) { throw "Stale platform dependency $dll" }
    }
    if (!$GameArtifacts) {
        $GameArtifacts = "$root/game"
        Invoke-LegacyBuild ($build + @("$Flipside/src/Flipside.Client","-p:WindEngineVersion=$EngineVersion",
            '-p:CopyLocalLockFileAssemblies=true','--artifacts-path',$GameArtifacts))
    }
    $modern = "$GameArtifacts/bin/Flipside.Client/release"
    $assets = "$GameArtifacts/bin/Flipside.Game/release/wind-assets"
    $dest = "$root/net35"
    Copy-Item $platform $dest -Recurse
    $adapter = Join-Path (Split-Path (Split-Path $tool)) "net35/ILBackport.WebSockets.dll"
    Copy-Item $adapter $dest
    foreach ($file in Get-ChildItem $assets -File) {
        $target = "$dest/wind-assets/$($file.Name)"
        if ((Test-Path $target) -and (Get-FileHash $file.FullName).Hash -ne (Get-FileHash $target).Hash) {
            throw "Different installed asset $target"
        }
        Copy-Item $file.FullName $target -Force
    }
    if (!(Test-Path "$dest/wind-assets/Flipside.catalog")) { throw 'Missing catalog' }
    $fx = "$env:WINDIR/Microsoft.NET/Framework/v2.0.50727"
    $ref = "${env:ProgramFiles(x86)}/Reference Assemblies/Microsoft/Framework/v3.5"
    $game = Get-Content flipside/net35.json -Raw | ConvertFrom-Json -AsHashtable
    $game.Remove('Exclude')
    $game.References = @('WindEngine')
    $game | ConvertTo-Json -Depth 8 | Set-Content "$root/game.json"
    $inputs = [ordered]@{'Flipside.Game'="$root/game.json";'Flipside.Network'='flipside/network.net35.json';'Flipside.Client'='flipside/client.net35.json'}
    if ($Window -eq 'Online' -and !$Relay) {
        Invoke-LegacyBuild ($build + @("$Flipside/tools/Flipside.Server","-p:WindEngineVersion=$EngineVersion",'--artifacts-path',"$root/relay"))
    }
    if ($Relay) {
        foreach ($projectPath in 'tools/Flipside.Server','tests/Flipside.Peer.Checks') {
            Invoke-LegacyBuild ($build + @("$Flipside/$projectPath","-p:WindEngineVersion=$EngineVersion",'--artifacts-path',"$root/relay"))
        }
        Copy-Item "$root/relay/bin/Flipside.Peer.Checks/release/Flipside.Peer.Checks.dll" $modern
        '{"Target":"net35","References":["WindEngine","Flipside.Game","Flipside.Network"]}' | Set-Content "$root/peer.json"
        $inputs['Flipside.Peer.Checks'] = "$root/peer.json"
    }
    foreach ($name in $inputs.Keys) {
        $profile = $inputs[$name]
        $config = Get-Content $profile -Raw | ConvertFrom-Json -AsHashtable
        $support = @()
        if ($config.ContainsKey('References')) { $support = @($config.References | ForEach-Object { "--support=$dest/$_.dll" }) }
        Invoke-LegacyBuild (@($tool,'build35',"$modern/$name.dll",$profile,$fx,$ref) + $support)
        $out = "$GameArtifacts/bin/Flipside.Client/ilbackport/release/net35/$name"
        Copy-Item "$out/$name.dll","$out/$name.dll.report.json" $dest
    }
    $csc = "$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
    $desktop = @($csc,'/nologo','/nostdlib','/noconfig','/optimize+','/unsafe-',
        "/r:$fx/mscorlib.dll","/r:$fx/System.dll","/r:$fx/System.Drawing.dll","/r:$fx/System.Windows.Forms.dll",
        "/r:$ref/System.Core.dll") + @(Get-ChildItem "$dest/*.dll" | ForEach-Object { "/r:$($_.FullName)" })
    foreach ($arch in 'x86','x64') {
        Invoke-LegacyBuild ($desktop + @("/platform:$arch","/out:$dest/play-$arch.exe",'tests/native/ClientWindow.cs'))
        if ($Relay) {
            Invoke-LegacyBuild ($desktop + @("/platform:$arch","/out:$dest/peer-$arch.exe",'tests/native/PeerRunner.cs'))
            Invoke-LegacyBuild ($desktop + @("/platform:$arch","/out:$dest/socket-$arch.exe",'tests/native/SocketChecks.cs'))
            & "$dest/socket-$arch.exe"
            if ($LASTEXITCODE) { throw "Socket checks failed $arch" }
        }
    }
    if ($Relay) {
        & ./tests/native/Run-Peers.ps1 -Desktop $dest -Modern "$root/relay" -Inputs (Resolve-Path "$Flipside/tests/Flipside.Checks/Fixtures/track1-dual.inputs").Path
    }
    if ($Window -eq 'Online') {
        & ./tests/native/Run-Peers.ps1 -Desktop $dest -Modern "$root/relay" -Lobby
        return
    }
    foreach ($arch in 'x86','x64') {
        if ($Window -eq 'Build') { break }
        $run = (New-Item -Type Directory "$root/play-$arch").FullName
        & "$dest/play-$arch.exe" $run $Window.ToLowerInvariant()
        if ($LASTEXITCODE) { throw "Client window failed $arch" }
        if ($Window -eq 'Race') {
            & "$dest/play-$arch.exe" $run 'reload'
            if ($LASTEXITCODE) { throw "Save reload failed $arch" }
        }
    }
} finally { Pop-Location }
