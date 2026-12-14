param([string]$Flipside = "$PSScriptRoot\..\Flipside", [switch]$SkipInput,[string]$WindEngine = "$PSScriptRoot\..\WindEngine")
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    function Invoke-Checked([string[]]$Arguments) {
        & dotnet @Arguments
        if ($LASTEXITCODE) { throw "dotnet failed (exit $LASTEXITCODE)" }
    }
    $out = Join-Path $PSScriptRoot 'out\netstandard2.0'
    $game=Join-Path $Flipside 'src\Flipside.Game'
    if (!$SkipInput) { Invoke-Checked @('build',"$game\Flipside.Game.csproj",'-c','Release','-p:NuGetAudit=false') }
    New-Item -Type Directory -Force -Path $out | Out-Null
    Invoke-Checked @('build','src','-c','Release','-p:StandardRefs=true')
    $cache=if($env:NUGET_PACKAGES){$env:NUGET_PACKAGES}else{"$env:USERPROFILE\.nuget\packages"}
    $std="$cache\netstandard.library\2.0.3\build\netstandard2.0\ref"
    $mem="$cache\system.memory\4.6.3\lib\netstandard2.0"
    $csc="$env:ProgramFiles\dotnet\sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
    $common=@($csc,'/nologo','/noconfig','/nostdlib','/unsafe-','/optimize+','/langversion:12','/define:NETSTANDARD2_0',"/r:$std\netstandard.dll","/r:$mem\System.Memory.dll")
    Invoke-Checked ($common+@('/target:library',"/out:$out\Legacy.dll")+(Get-ChildItem runtime\*.cs).FullName)
    Invoke-Checked ($common+@('/target:library',"/out:$out\Levels.dll","/r:$out\Legacy.dll",'flipside\Levels.cs'))

    $tool='src\bin\Release\net10.0\ILBackport.dll'
    $wind="$WindEngine\src\WindEngine\bin\Release\net10.0\WindEngine.dll"
    if (!$SkipInput) { Invoke-Checked @('build',"$WindEngine\src\WindEngine",'-c','Release','-f','net10.0','-p:NuGetAudit=false') }
    Invoke-Checked @($tool,"$game\bin\Release\net10.0\Flipside.Game.dll",$out,$std,$mem,'flipside/netstandard2.0.json')
    Invoke-Checked @($tool,$wind,$out,$std,$mem,'profiles/wind.netstandard2.0.json')
    Copy-Item "$Flipside\assets\levels" -Destination $out -Recurse -Force
    Invoke-Checked ($common+@("/r:$out\Legacy.dll","/r:$out\Levels.dll","/r:$out\Flipside.Game.dll",'/target:exe',"/out:$out\Replay.dll",'tests\Replay.cs'))
    '{"runtimeOptions":{"tfm":"netcoreapp3.1","framework":{"name":"Microsoft.NETCore.App","version":"3.1.0"}}}' | Set-Content "$out\Replay.runtimeconfig.json"
} finally { Pop-Location }
