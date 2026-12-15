param(
    [string]$Flipside="$PSScriptRoot/../Flipside",
    [string]$WindEngine="$PSScriptRoot/../WindEngine",
    [string]$EngineVersion='0.1.0-dev.90',
    [ValidateRange(1,15)][int]$LastTrack=1
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    function Invoke-Checked([string[]]$Arguments) {
        dotnet @Arguments
        if ($LASTEXITCODE) { throw "dotnet failed: $Arguments" }
    }
    $root=(New-Item -ItemType Directory "out/game-$([guid]::NewGuid().ToString('N'))").FullName
    "Evidence $root"
    $game="$root/game/bin/Flipside.Game/release"
    $core="$root/engine/bin/WindEngine/release_net10.0/WindEngine.dll"
    $fixtures=(Resolve-Path "$Flipside/tests/Flipside.Checks/Fixtures").Path
    $build=@('build','-c','Release','-p:NuGetAudit=false')
    Invoke-Checked ($build+@("$Flipside/src/Flipside.Game","-p:WindEngineVersion=$EngineVersion",'--artifacts-path',"$root/game"))
    Invoke-Checked ($build+@('tests/Replay.csproj',"-p:EngineVersion=$EngineVersion","-p:GameDir=$game",'--artifacts-path',"$root/modern"))
    Invoke-Checked ($build+@("$WindEngine/src/WindEngine",'-f','net10.0','-p:CopyLocalLockFileAssemblies=true','--artifacts-path',"$root/engine"))
    $reference="$root/modern/bin/Replay/release/Replay.dll"
    $options=@('0',"$LastTrack",'1',$fixtures)
    dotnet $reference @options > "$root/baseline.txt"
    if ($LASTEXITCODE) { throw 'Modern replay failed' }
    $expected=(Get-FileHash "$root/baseline.txt").Hash
    function Compare-Output([string]$Name,[string]$File) {
        if ($LASTEXITCODE -or (Get-FileHash $File).Hash -ne $expected) { throw "Replay mismatch on $Name" }
        "PASS $Name $expected"
    }
    function Assert-GameInput([string]$Dir) {
        if ((Test-Path "$Dir/Levels.dll") -or (Test-Path "$Dir/levels")) { throw "Unexpected level adapter in $Dir" }
        $files = @(Get-ChildItem "$game/wind-assets" -File)
        if (!$files.Count -or (Compare-Object $files.Name @(Get-ChildItem "$Dir/wind-assets" -File -Name))) {
            throw "Unexpected asset list in $Dir"
        }
        foreach ($file in $files) {
            if ((Get-FileHash $file.FullName).Hash -ne (Get-FileHash "$Dir/wind-assets/$($file.Name)").Hash) {
                throw "Asset mismatch $($file.Name)"
            }
        }
        "PASS $($files.Count) installed assets in $Dir"
    }
    # Keep the restored package as a reference, then run the exact .NET 10
    # input to the converter with the same game IL and installed content.
    $stock="$root/stock"
    Copy-Item -LiteralPath (Split-Path $reference) -Destination $stock -Recurse
    Copy-Item -LiteralPath $core -Destination $stock -Force
    foreach ($file in @(Get-ChildItem -LiteralPath (Split-Path $core) -Filter '*.dll') + @(Get-Item "$game/Flipside.Game.dll")) {
        if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath "$stock/$($file.Name)").Hash) {
            throw "Mismatched .NET 10 replay input $($file.Name)"
        }
    }
    Assert-GameInput $stock
    dotnet "$stock/Replay.dll" @options > "$root/stock.txt"
    Compare-Output 'net10.0 stock input' "$root/stock.txt"
    $dir="$root/net35"
    $fx="$env:WINDIR\Microsoft.NET\Framework\v2.0.50727"
    $ref="$([Environment]::GetFolderPath('ProgramFilesX86'))\Reference Assemblies\Microsoft\Framework\v3.5"
    $tool='src/bin/Release/net10.0/ILBackport.dll'
    & ./build-engine-desktop.ps1 -Output $dir -Core $core -WindEngine $WindEngine
    $report=Get-Content "$dir/WindEngine.dll.report.json" -Raw|ConvertFrom-Json -AsHashtable
    if ($report.Total -ne $report.Compatible.Count -or $report.Blocked.Count -or
        $report.OmittedMembers.Count -or $report.RejectBodies.Count) { throw 'Incomplete desktop engine' }
    "PASS full CLR 2 Core $($report.Compatible.Count)/$($report.Total)"
    $profile=Get-Content flipside/net35.json -Raw|ConvertFrom-Json -AsHashtable
    $profile.Remove('Exclude')
    $profile.References=@('WindEngine')
    $profile|ConvertTo-Json -Depth 8|Set-Content "$dir/game.json"
    Invoke-Checked @($tool,"$game/Flipside.Game.dll",$dir,$fx,$ref,"$dir/game.json")
    # Use the actual installed catalog. No loose levels or XML adapter on CLR 2.
    Copy-Item "$game/wind-assets" $dir -Recurse
    Assert-GameInput $dir
    $csc="$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
    foreach ($arch in 'x86','x64') {
        Invoke-Checked @($csc,'/nologo','/noconfig','/nostdlib','/optimize+','/unsafe+',"/platform:$arch",
            "/r:$fx/mscorlib.dll","/r:$fx/System.dll","/r:$ref/System.Core.dll","/r:$dir/Legacy.dll",
            "/r:$dir/WindEngine.dll","/out:$dir/Resident-$arch.exe",'tests/native/Resident.cs')
        & "$dir/Resident-$arch.exe"
        if ($LASTEXITCODE) { throw "Native memory lifetime check failed on $arch" }
        Invoke-Checked @($csc,'/nologo','/noconfig','/nostdlib','/optimize+','/unsafe-',"/platform:$arch",
            "/r:$fx/mscorlib.dll","/r:$fx/System.dll","/r:$ref/System.Core.dll","/r:$dir/Legacy.dll",
            "/r:$dir/Flipside.Game.dll","/r:$dir/WindEngine.dll","/out:$dir/Replay-$arch.exe",'tests/Replay.cs')
        & "$dir/Replay-$arch.exe" @options > "$dir/$arch.txt"
        Compare-Output "net35 $arch" "$dir/$arch.txt"
    }
    # Both Standard targets use full converted Core and the corresponding NuGet runtime assets.
    foreach ($target in 'netstandard2.0','netstandard2.1') {
        & ./build-standard.ps1 -Target $target -SkipInput -Output "$root/$target" -Flipside $Flipside `
            -GameDll "$game/Flipside.Game.dll" -WindDll $core -WindEngine $WindEngine -TestPlatform
        Assert-GameInput "$root/$target"
        dotnet "$root/$target/Replay.dll" @options > "$root/$target.txt"
        Compare-Output $target "$root/$target.txt"
    }
} finally { Pop-Location }
