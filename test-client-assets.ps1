param(
    [string]$Flipside="$PSScriptRoot/../Flipside",
    [string]$WindEngine="$PSScriptRoot/../WindEngine",
    [string]$EngineVersion='0.1.0-dev.90',
    [ValidateSet('None','Title','Race')][string]$Window='None'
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
    Invoke-ClientBuild ($build + @("$WindEngine/src/WindEngine",'-f','net10.0','-p:CopyLocalLockFileAssemblies=true',
        '--artifacts-path',"$root/engine"))
    & ./build-engine-desktop.ps1 -Core $core -Output $dest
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

    Invoke-ClientBuild ($flags + $refs + @("/out:$modern/Textures.exe",'tests/native/TextureHost.cs'))
    Copy-Item "$modern/JsonTitle.runtimeconfig.json" "$modern/Textures.runtimeconfig.json"
    Invoke-ClientBuild ($flags + $refs + @("/r:$modern/WindEngine.dll","/out:$modern/InlineClient.exe",'tests/native/InlineClient.cs'))
    Copy-Item "$modern/JsonTitle.runtimeconfig.json" "$modern/InlineClient.runtimeconfig.json"
    Invoke-ClientBuild @("$modern/InlineClient.exe",'10')
    '{"Target":"net35","References":["WindEngine"],"LowerSpanReturns":true}' | Set-Content "$dest/view.json"
    $coreReport = Get-Content "$dest/WindEngine.dll.report.json" -Raw | ConvertFrom-Json -AsHashtable
    if ($coreReport.OmittedMembers.Count -or $coreReport.SpanReturns.Count -ne 57) { throw 'Core view return coverage' }
    $borrows = $coreReport.InlineBorrows
    if (!$coreReport.InferNativeInlineBorrows -or $coreReport.NativeInlineBorrows.Count -or
        $borrows.Sites.Count -lt 28 -or $borrows.StackSites -lt 150 -or $borrows.PinnedSites -lt 72 -or
        $borrows.PinLocals -ne 9 -or $borrows.CheckedParameters.Count -lt 36) { throw 'Core borrow coverage' }
    "Inline borrows $($borrows.Sites.Count) methods, $($borrows.StackSites) stack, $($borrows.PinnedSites) pinned sites, $($borrows.PinLocals) pins"
    Invoke-ClientBuild @($tool,"$modern/InlineClient.exe",$dest,$fx,$ref,"$dest/view.json")
    '{"Target":"net35","References":["WindEngine"]}' | Set-Content "$dest/strict.json"
    foreach ($case in 'ESCAPE','LOCAL_ESCAPE','CAPTURE') {
        Invoke-ClientBuild ($flags + $refs + @("/define:$case",'/target:library',"/r:$modern/WindEngine.dll",
            "/out:$modern/$case.dll",'tests/native/InlineClient.cs'))
        $mode = if ($case -eq 'ESCAPE') { 'strict' } else { 'view' }
        dotnet $tool "$modern/$case.dll" $dest $fx $ref "$dest/$mode.json" *> "$root/$case.log"
        if (!$LASTEXITCODE -or (Test-Path "$dest/$case.dll") -or
            !(Select-String -LiteralPath "$root/$case.log" -SimpleMatch 'Unsupported exported inline view')) {
            throw "Expected unsupported inline return to fail conversion for $case"
        }
    }
    'class ViewRunner { static int Main(string[] args) => InlineClient.Main(args); }' | Set-Content "$root/ViewRunner.cs"
    Invoke-ClientBuild @("$modern/Textures.exe","$modern/WindEngine.dll","$root/reference.tex",'10')
    $game = Get-Content flipside/net35.json -Raw | ConvertFrom-Json -AsHashtable
    $game.Remove('Exclude')
    $game.References = @('WindEngine')
    $game | ConvertTo-Json -Depth 8 | Set-Content "$dest/game.json"
    Invoke-ClientBuild @($tool,"$modern/Flipside.Game.dll",$dest,$fx,$ref,"$dest/game.json")
    Invoke-ClientBuild @($tool,"$modern/Flipside.Network.dll",$dest,$fx,$ref,'flipside/offline.net35.json')
    Invoke-ClientBuild @($tool,"$modern/Flipside.Client.dll",$dest,$fx,$ref,'flipside/client.net35.json')
    $profile = Get-Content flipside/client.net35.json -Raw | ConvertFrom-Json -AsHashtable
    $profile.Remove('SnapshotDictionaries')
    $profile.References += @('Flipside.Client')
    $profile | ConvertTo-Json -Depth 8 | Set-Content "$dest/probe.json"
    Invoke-ClientBuild @($tool,"$modern/JsonTitle.exe",$dest,$fx,$ref,"$dest/probe.json")
    'class Runner { static int Main(string[] args) => JsonTitle.Main(args); }' | Set-Content "$root/Runner.cs"
    foreach ($arch in 'x86','x64') {
        Invoke-ClientBuild ($flags + @("/platform:$arch","/r:$fx/mscorlib.dll","/r:$dest/InlineClient.exe",
            "/out:$dest/View-$arch.exe","$root/ViewRunner.cs"))
        & "$dest/View-$arch.exe" 2
        if ($LASTEXITCODE) { throw "Inline view mismatch on $arch" }
        Invoke-ClientBuild ($flags + @("/platform:$arch","/r:$fx/mscorlib.dll",
            "/out:$dest/CheckViews-$arch.exe",'tests/native/CheckSpanReturns.cs'))
        & "$dest/CheckViews-$arch.exe" "$dest/WindEngine.dll"
        if ($LASTEXITCODE) { throw "Core view address mismatch on $arch" }
        Invoke-ClientBuild ($flags + @("/platform:$arch","/r:$fx/mscorlib.dll","/r:$fx/System.dll",
            "/out:$dest/Textures-$arch.exe",'tests/native/TextureHost.cs'))
        & "$dest/Textures-$arch.exe" "$dest/WindEngine.dll" "$root/$arch.tex" 2
        if ($LASTEXITCODE -or (Get-FileHash "$root/$arch.tex").Hash -ne (Get-FileHash "$root/reference.tex").Hash) {
            throw "Decoder mismatch on $arch"
        }
        "PASS textures $arch $((Get-FileHash "$root/$arch.tex").Hash)"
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
    if ($Window -ne 'None') {
        & ./test-legacy-host.ps1 -WindEngine $WindEngine -GameArtifacts "$root/game" -Window $Window
    }
} finally {
    if ($server) { $server.Dispose() }
    Pop-Location
}
