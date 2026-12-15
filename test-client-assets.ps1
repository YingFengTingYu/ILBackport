param(
    [string]$Flipside="$PSScriptRoot/../Flipside",
    [string]$WindEngine="$PSScriptRoot/../WindEngine",
    [string]$EngineVersion='0.1.0-dev.90'
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
$server = $null
try {
    function Invoke-ClientBuild([string[]]$Arguments) {
        dotnet @Arguments
        if ($LASTEXITCODE) { throw "dotnet failed: $Arguments" }
    }
    $root = (New-Item -ItemType Directory "out/client-assets-$([guid]::NewGuid())").FullName
    "Evidence $root"
    $modern = "$root/game/bin/Flipside.Client/release"
    $assets = "$root/game/bin/Flipside.Game/release/wind-assets"
    $core = "$root/engine/bin/WindEngine/release_net10.0/WindEngine.dll"
    $dest = "$root/net35"
    $build = @('build','-c','Release','-p:NuGetAudit=false')
    Invoke-ClientBuild ($build + @("$Flipside/src/Flipside.Client","-p:WindEngineVersion=$EngineVersion",
        '-p:CopyLocalLockFileAssemblies=true','--artifacts-path',"$root/game"))
    Invoke-ClientBuild ($build + @("$WindEngine/src/WindEngine",'-f','net10.0','--artifacts-path',"$root/engine"))
    Invoke-ClientBuild ($build + @('ports/Zstd','--artifacts-path',"$root/zstd"))
    & ./build-json.ps1 -Output $dest
    $fx = "$env:WINDIR/Microsoft.NET/Framework/v2.0.50727"
    $ref = "${env:ProgramFiles(x86)}/Reference Assemblies/Microsoft/Framework/v3.5"
    $tool = 'src/bin/Release/net10.0/ILBackport.dll'
    $csc = "$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
    $flags = @($csc,'/nologo','/nostdlib','/noconfig','/optimize+','/unsafe-')
    $net10 = (Get-ChildItem "$env:ProgramFiles/dotnet/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0" -Directory | Select-Object -Last 1).FullName
    $refs = @(Get-ChildItem "$net10/*.dll" | ForEach-Object { "/r:$($_.FullName)" })
    Copy-Item $core $modern -Force
    foreach ($path in $modern,$dest) {
        $data = (New-Item -ItemType Directory -Force "$path/wind-assets").FullName
        foreach ($file in Get-ChildItem $assets -File) {
            Copy-Item $file.FullName $data -Force
            if ((Get-FileHash "$data/$($file.Name)").Hash -ne (Get-FileHash $file.FullName).Hash) { throw 'Content mismatch' }
        }
        if (!(Test-Path "$data/Flipside.catalog")) { throw 'Missing catalog' }
    }
    foreach ($file in 'Flipside.Client','Flipside.Game','WindEngine') {
        "$file input $((Get-FileHash "$modern/$file.dll").Hash)"
    }
    Invoke-ClientBuild ($flags + $refs + @("/r:$modern/WindEngine.dll","/r:$modern/Flipside.Game.dll",
        "/out:$modern/JsonTitle.exe",'tests/native/JsonTitle.cs'))
    '{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}' | Set-Content "$modern/JsonTitle.runtimeconfig.json"
    Add-Type -Path tests/native/AssetServer.cs
    $server = [AssetServer]::new($assets)
    Invoke-ClientBuild @("$modern/JsonTitle.exe","$root/reference.bin",'10',$server.Address)
    $expected = (Get-FileHash "$root/reference.bin").Hash
    if ((Get-FileHash "$root/reference.bin.cached").Hash -ne $expected) { throw 'Modern offline cache mismatch' }

    $zstd = (Get-ChildItem "$root/zstd/bin" -Filter ILBackport.Zstd.dll -Recurse -File | Select-Object -First 1).FullName
    Invoke-ClientBuild @($tool,$zstd,$dest,$fx,$ref,'net35')
    $profile = Get-Content profiles/resources.net35.json -Raw | ConvertFrom-Json -AsHashtable
    $profile.Include += @('WindEngine.Transform2D','WindEngine.Rect','WindEngine.Graphics.Drawing.Color',
        'WindEngine.Buffer','WindEngine.Graphics.Rendering.RenderConstantCache','WindEngine.Graphics.Geometry.PerspectiveCamera3D',
        'WindEngine.App.Storage.FixedSizeUserData','WindEngine.App.Storage.DirectoryUserData','WindEngine.Input.GamepadVibrationTimer',
        'WindEngine.App.Storage.GameStorage')
    $profile | ConvertTo-Json -Depth 8 | Set-Content "$dest/core.json"
    Invoke-ClientBuild @($tool,$core,$dest,$fx,$ref,"$dest/core.json")
    $game = Get-Content flipside/net35.json -Raw | ConvertFrom-Json -AsHashtable
    $game.References = @('WindEngine')
    $game | ConvertTo-Json -Depth 8 | Set-Content "$dest/game.json"
    Invoke-ClientBuild @($tool,"$modern/Flipside.Game.dll",$dest,$fx,$ref,"$dest/game.json")
    Invoke-ClientBuild @($tool,"$modern/Flipside.Client.dll",$dest,$fx,$ref,'flipside/client-assets.net35.json')
    $profile = Get-Content flipside/client-assets.net35.json -Raw | ConvertFrom-Json -AsHashtable
    $profile.Remove('StaticContainers')
    $profile.Remove('MethodRoots')
    $profile.References += @('Flipside.Client')
    $profile | ConvertTo-Json -Depth 8 | Set-Content "$dest/probe.json"
    Invoke-ClientBuild @($tool,"$modern/JsonTitle.exe",$dest,$fx,$ref,"$dest/probe.json")
    'class Runner { static int Main(string[] args) => JsonTitle.Main(args); }' | Set-Content "$root/Runner.cs"
    foreach ($arch in 'x86','x64') {
        Invoke-ClientBuild ($flags + @("/platform:$arch","/r:$fx/mscorlib.dll","/r:$dest/JsonTitle.exe","/out:$dest/$arch.exe","$root/Runner.cs"))
        & "$dest/$arch.exe" "$root/$arch.bin" 2 $server.Address
        if ($LASTEXITCODE -or (Get-FileHash "$root/$arch.bin").Hash -ne $expected) { throw "Client mismatch on $arch" }
        if ((Get-FileHash "$root/$arch.bin.cached").Hash -ne $expected) { throw "Offline cache mismatch on $arch" }
        foreach ($suffix in 'save','content') {
            if ((Get-FileHash "$root/$arch.bin.$suffix").Hash -ne (Get-FileHash "$root/reference.bin.$suffix").Hash) {
                throw "$suffix bytes differ on $arch"
            }
        }
        "PASS CLR 2 $arch $expected"
    }
    foreach ($file in Get-ChildItem $assets -File) {
        $hash = (Get-FileHash $file.FullName).Hash
        foreach ($folder in 'reference','x86','x64') {
            if ((Get-FileHash "$root/$folder.bin.cache/$($file.Name)").Hash -ne $hash) { throw $file.Name }
        }
        "Verified cache $($file.Name) $hash"
    }
} finally {
    if ($server) { $server.Dispose() }
    Pop-Location
}
