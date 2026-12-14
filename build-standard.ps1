param([string]$Flipside = "$PSScriptRoot\..\Flipside", [ValidateSet('netstandard2.0','netstandard2.1')][string]$Target='netstandard2.0', [switch]$SkipInput,
    [string]$Output, [string]$GameDll, [string]$WindDll,
    [string]$WindEngine = "$PSScriptRoot\..\WindEngine")
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    function Invoke-Checked([string[]]$Arguments) {
        & dotnet @Arguments
        if ($LASTEXITCODE) { throw "dotnet failed (exit $LASTEXITCODE)" }
    }
    $out = if ($Output) { $Output } else { Join-Path $PSScriptRoot "out\$Target" }
    $game=Join-Path $Flipside 'src\Flipside.Game'
    if (!$SkipInput) { Invoke-Checked @('build',"$game\Flipside.Game.csproj",'-c','Release','-p:NuGetAudit=false') }
    New-Item -Type Directory -Force -Path $out | Out-Null
    Invoke-Checked @('build','src','-c','Release',"-p:StandardRefs=$($Target -eq 'netstandard2.0')","-p:StandardResourceRefs=$($Target -eq 'netstandard2.0')")
    $cache=if($env:NUGET_PACKAGES){$env:NUGET_PACKAGES}else{"$env:USERPROFILE\.nuget\packages"}
    $config=Get-Content profiles/resources.netstandard2.1.json -Raw|ConvertFrom-Json -AsHashtable
    $config.Target=$Target
    if ($Target -eq 'netstandard2.0') {
        $std="$cache\netstandard.library\2.0.3\build\netstandard2.0\ref"
        $mem="$cache\system.memory\4.6.3\lib\netstandard2.0"
        # ValueTask and ArrayPool live outside the 2.0 reference surface.
        Copy-Item "$cache/system.buffers/4.6.1/lib/netstandard2.0/System.Buffers.dll",
            "$cache/system.threading.tasks.extensions/4.6.3/lib/netstandard2.0/System.Threading.Tasks.Extensions.dll" $out -Force
        $config.References+=@('System.Buffers','System.Threading.Tasks.Extensions')
        $platform=@('/define:NETSTANDARD2_0','/define:STANDARD_TASKS',"/r:$mem/System.Memory.dll",
            "/r:$out/System.Buffers.dll","/r:$out/System.Threading.Tasks.Extensions.dll")
    } else {
        $std=$mem=(Get-ChildItem "$env:ProgramFiles/dotnet/packs/NETStandard.Library.Ref/2.1.*/ref/netstandard2.1" -Directory | Select-Object -Last 1).FullName
        $platform=@('/define:NETSTANDARD2_1')
    }
    $csc="$env:ProgramFiles\dotnet\sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
    $common=@($csc,'/nologo','/noconfig','/nostdlib','/unsafe-','/optimize+','/langversion:12',"/r:$std\netstandard.dll") + $platform
    Invoke-Checked ($common+@('/unsafe+','/define:NATIVE_ALLOC','/target:library',"/out:$out\Legacy.dll")+(Get-ChildItem runtime\*.cs).FullName)

    $tool='src\bin\Release\net10.0\ILBackport.dll'
    if (!$WindDll) { $WindDll="$WindEngine\src\WindEngine\bin\Release\net10.0\WindEngine.dll" }
    if (!$GameDll) { $GameDll="$game\bin\Release\net10.0\Flipside.Game.dll" }
    if (!$SkipInput) { Invoke-Checked @('build',"$WindEngine\src\WindEngine",'-c','Release','-f','net10.0','-p:NuGetAudit=false') }
    Invoke-Checked @('build','ports/Zstd','-c','Release','-p:NuGetAudit=false')
    Invoke-Checked @($tool,'ports/Zstd/bin/Release/net10.0/ILBackport.Zstd.dll',$out,$std,$mem,$Target)
    $config | ConvertTo-Json -Depth 10 | Set-Content "$out/engine.json"
    Invoke-Checked @($tool,$WindDll,$out,$std,$mem,"$out/engine.json")
    $gameProfile=Get-Content flipside/netstandard2.0.json -Raw|ConvertFrom-Json -AsHashtable
    $gameProfile.Target=$Target
    $gameProfile.References=@('WindEngine')
    $gameProfile | ConvertTo-Json -Depth 10 | Set-Content "$out/game.json"
    Invoke-Checked @($tool,$GameDll,$out,$std,$mem,"$out/game.json")
    $assets=Join-Path (Split-Path $GameDll) 'wind-assets'
    if (!(Test-Path "$assets/Flipside.catalog")) { throw "Missing WindPack catalog in $assets" }
    Copy-Item -LiteralPath $assets -Destination $out -Recurse -Force
    Invoke-Checked ($common+@("/r:$out/Legacy.dll","/r:$out/WindEngine.dll","/r:$out/Flipside.Game.dll",'/target:exe',"/out:$out/Replay.dll",'tests/Replay.cs'))
    '{"runtimeOptions":{"tfm":"netcoreapp3.1","framework":{"name":"Microsoft.NETCore.App","version":"3.1.0"}}}' | Set-Content "$out\Replay.runtimeconfig.json"
} finally { Pop-Location }
