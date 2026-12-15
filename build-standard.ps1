param([string]$Flipside = "$PSScriptRoot\..\Flipside", [ValidateSet('netstandard2.0','netstandard2.1')][string]$Target='netstandard2.0', [switch]$SkipInput,
    [string]$Output, [string]$GameDll, [string]$WindDll,
    [string]$WindEngine = "$PSScriptRoot\..\WindEngine", [switch]$TestPlatform)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    function Invoke-Checked([string[]]$Arguments) {
        & dotnet @Arguments
        if ($LASTEXITCODE) { throw "dotnet failed (exit $LASTEXITCODE)" }
    }
    $out = if ($Output) { $Output } else { Join-Path $PSScriptRoot "out\$Target" }
    $out = (New-Item -Type Directory -Force -Path $out).FullName
    $work = (New-Item -Type Directory "out/standard-$([guid]::NewGuid())").FullName
    $stage = (New-Item -Type Directory "$work/input").FullName
    $game = Join-Path $Flipside 'src/Flipside.Game'
    if (!$SkipInput) {
        Invoke-Checked @('build',"$game/Flipside.Game.csproj",'-c','Release','-p:NuGetAudit=false')
        Invoke-Checked @('build',"$WindEngine/src/WindEngine",'-c','Release','-f','net10.0','-p:NuGetAudit=false')
    }
    if (!$WindDll) { $WindDll="$WindEngine/src/WindEngine/bin/Release/net10.0/WindEngine.dll" }
    if (!$GameDll) { $GameDll="$game/bin/Release/net10.0/Flipside.Game.dll" }
    $assets = Join-Path (Split-Path $GameDll) 'wind-assets'
    if (!(Test-Path "$assets/Flipside.catalog")) { throw "Missing WindPack catalog in $assets" }
    Invoke-Checked @('build','src','-c','Release',"-p:StandardRefs=$($Target -eq 'netstandard2.0')")
    # Use the same restore for the converter and the SDK-generated .deps.json.
    # A loose DLL next to the host cannot override Core 3.1's older Unsafe.
    $sdkArgs = @('tests/native/StandardReplay.csproj',"--artifacts-path","$work/sdk",
        "-p:StandardTarget=$Target","-p:PortDirectory=$stage")
    Invoke-Checked (@('restore') + $sdkArgs)
    $graph = Get-Content "$work/sdk/obj/StandardReplay/project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
    $refs = foreach ($entry in $graph.targets[$Target].GetEnumerator()) {
        if (!$entry.Value.Contains('runtime')) { continue }
        $package = $graph.libraries[$entry.Key].path
        foreach ($file in $entry.Value.runtime.Keys) {
            if ($file -notlike '*.dll') {continue}
            $path = $graph.packageFolders.Keys | ForEach-Object {"$_/$package/$file"} |
                Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
            if (!$path) {throw "Unresolved $package/$file"}
            Copy-Item -LiteralPath $path -Destination $stage
            $name = [IO.Path]::GetFileNameWithoutExtension($file)
            if ($name -ne 'System.Memory') { $name }
        }
    }
    $config = @{
        Target=$Target
        References=@($refs)
        Types=@{
            'Microsoft.Win32.SafeHandles.SafeFileHandle'='ILBackport.PositionedReader'
            'System.Threading.CancellationTokenRegistration'='ILBackport.Registration'
        }
    }
    if ($Target -eq 'netstandard2.0') {
        $std = $graph.packageFolders.Keys | ForEach-Object {"$_/netstandard.library/2.0.3/build/netstandard2.0/ref"} |
            Where-Object {Test-Path "$_/netstandard.dll"} | Select-Object -First 1
        if (!$std) { throw 'Missing NETStandard.Library 2.0.3 references' }
        $mem = $stage
        $platform = @('/define:NETSTANDARD2_0','/define:STANDARD_TASKS','/define:STANDARD_VECTORS',
            "/r:$mem/System.Memory.dll","/r:$stage/System.Buffers.dll","/r:$stage/System.Threading.Tasks.Extensions.dll")
        $config.Types['System.Drawing.Color']='ILBackport.NamedColor'
        $config.LowerSpanReturns=$true
        $config.InferNativeInlineBorrows=$true
    } else {
        $std=$mem=(Get-ChildItem "$env:ProgramFiles/dotnet/packs/NETStandard.Library.Ref/2.1.*/ref/netstandard2.1" -Directory | Select-Object -Last 1).FullName
        $platform=@('/define:NETSTANDARD2_1')
    }
    $csc="$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
    Invoke-Checked (@($csc,'/nologo','/noconfig','/nostdlib','/unsafe+','/optimize+','/langversion:12',
        '/define:NATIVE_ALLOC','/define:STANDARD_TIME','/target:library',"/out:$stage/Legacy.dll",
        "/r:$std/netstandard.dll") + $platform + (Get-ChildItem runtime/*.cs).FullName)
    $tool='src/bin/Release/net10.0/ILBackport.dll'
    $config | ConvertTo-Json -Depth 10 | Set-Content "$stage/engine.json"
    Invoke-Checked @($tool,$WindDll,$stage,$std,$mem,"$stage/engine.json")
    $gameProfile=Get-Content flipside/netstandard2.0.json -Raw|ConvertFrom-Json -AsHashtable
    $gameProfile.Remove('Exclude')
    $gameProfile.Target=$Target
    $gameProfile.References=@('WindEngine') + $refs
    $gameProfile | ConvertTo-Json -Depth 10 | Set-Content "$stage/game.json"
    Invoke-Checked @($tool,$GameDll,$stage,$std,$mem,"$stage/game.json")
    foreach ($name in 'WindEngine','Flipside.Game') {
        $report=Get-Content "$stage/$name.dll.report.json" -Raw|ConvertFrom-Json -AsHashtable
        if ($report.Total -ne $report.Compatible.Count -or $report.Blocked.Count -or
            $report.OmittedMembers.Count -or $report.RejectBodies.Count) {throw "Incomplete $name on $Target"}
        "PASS full $Target $name $($report.Compatible.Count)/$($report.Total)"
    }
    Invoke-Checked (@('build') + $sdkArgs + @('-c','Release','--no-restore','-o',$out))
    foreach ($name in 'Legacy','WindEngine','Flipside.Game') {
        if ((Get-FileHash "$stage/$name.dll").Hash -ne (Get-FileHash "$out/$name.dll").Hash) {throw "Wrong host input $name"}
    }
    Copy-Item "$stage/*.report.json" $out -Force
    Copy-Item -LiteralPath $assets -Destination $out -Recurse -Force
    '{"runtimeOptions":{"tfm":"netcoreapp3.1","framework":{"name":"Microsoft.NETCore.App","version":"3.1.0"}}}' | Set-Content "$out/Replay.runtimeconfig.json"
    if ($TestPlatform) {
        $net10 = (Get-ChildItem "$env:ProgramFiles/dotnet/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0" -Directory | Select-Object -Last 1).FullName
        $args10 = @(Get-ChildItem "$net10/*.dll" | ForEach-Object {"/r:$($_.FullName)"})
        $probe = "$work/StandardApi.dll"
        Invoke-Checked (@($csc,'/nologo','/nostdlib','/noconfig','/optimize+','/target:exe',"/out:$probe",'tests/native/StandardApi.cs')+$args10)
        '{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}'|Set-Content "$work/StandardApi.runtimeconfig.json"
        Invoke-Checked @($probe)
        Invoke-Checked @($tool,$probe,$stage,$std,$mem,"$stage/engine.json")
        Copy-Item "$stage/StandardApi.dll" $out -Force
        Invoke-Checked @('exec','--runtimeconfig',"$out/Replay.runtimeconfig.json",'--depsfile',"$out/Replay.deps.json","$out/StandardApi.dll")
    }
} finally { Pop-Location }
