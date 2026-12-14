param([string]$WindEngine="$PSScriptRoot\..\WindEngine",[string]$Flipside="$PSScriptRoot\..\Flipside",[switch]$SkipPack)
Push-Location $PSScriptRoot
try {
    . .\tests\d3d9\common.ps1
    if (!$SkipPack) { & .\pack-build.ps1 }
    $version = ([xml](Get-Content -Raw build/ILBackport.Build.csproj)).Project.PropertyGroup.Version
    $root = (New-Item -ItemType Directory -Path "out\build-$([guid]::NewGuid().ToString('N'))").FullName
    Write-Host "Evidence $root"
    $src = Export-Engine $WindEngine $root
    $game = (New-Item -ItemType Directory -Path "$root\Flipside").FullName
    git -C $Flipside archive -o "$root\game.tar" ece340515f2eb1c4609591e629e59a656b3f8e77 src/Flipside.Game src/Flipside.Network/MatchLimits.cs 'Directory.*' assets
    Assert-Exit 'Flipside archive'
    tar -xf "$root\game.tar" -C $game
    Assert-Exit 'Flipside snapshot'

    $direct = "$src\$d9\WindEngine.Graphics.Direct3D9.csproj"
    $core = "$src\src\WindEngine\WindEngine.csproj"
    $logic = "$game\src\Flipside.Game\Flipside.Game.csproj"
    $adapters = "$root\test adapters"
    $profiles = @{
        $direct = 'profiles/d3d9.json'
        $core = 'profiles/d3d9-core.json'
        $logic = 'flipside/net35.json'
    }
    foreach ($project in $direct,$core,$logic) {
        $profile = (Resolve-Path $profiles[$project]).Path
        $support = foreach ($id in (Get-Content -Raw $profile | ConvertFrom-Json).References) {
            if ($id -ne 'WindEngine') { "    <ILBackportSupport Include=`"$adapters\$id.dll`" />" }
        }
        $xml = Get-Content -Raw $project
        $xml.Replace('</Project>', @"
  <ItemGroup>
    <PackageReference Include="ILBackport.Build" Version="$version" PrivateAssets="all" />
$($support -join [Environment]::NewLine)
  </ItemGroup>
  <PropertyGroup Condition="'`$(TestModernOnly)' != 'true'">
    <ILBackportTarget>net35</ILBackportTarget>
    <ILBackportProfile>$adapters\$([IO.Path]::GetFileName($profile))</ILBackportProfile>
  </PropertyGroup>
</Project>
"@) | Set-Content $project -Encoding utf8
    }
    $modernCore="$src\src\WindEngine\bin\Release\net10.0\WindEngine.dll"
    $modernDx="$src\$d9\bin\Release\net10.0-windows"
    $modernGame="$game\src\Flipside.Game\bin\Release\net10.0\Flipside.Game.dll"
    $downCore="$src\src\WindEngine\bin\Release\ilbackport\net10.0\net35\WindEngine"
    $downDx="$src\$d9\bin\Release\ilbackport\net10.0-windows\net35\WindEngine.Graphics.Direct3D9"
    $downGame="$game\src\Flipside.Game\bin\Release\ilbackport\net10.0\net35\Flipside.Game"
    $modernFiles=@($modernCore,"$modernDx\WindEngine.Graphics.Direct3D9.dll",$modernGame)
    foreach ($project in $direct,$logic) {
        dotnet restore $project --packages "$root\packages" --source "$pwd\out\feed" --source "$WindEngine\artifacts\packages" --source "$env:USERPROFILE\.nuget\packages" -p:NuGetAudit=false
        Assert-Exit "restore $project"
    }
    $pkg = "$root\packages\ilbackport.build\$version"
    $runtime = "$pkg\tools\net35\Legacy.dll"
    & .\tests\d3d9\support.ps1 $src $adapters $runtime
    foreach ($path in $profiles.Values) { Copy-Item $path $adapters }
    dotnet $csc @common /target:library /unsafe- "/r:$runtime" "/out:$adapters\Levels.dll" flipside/Levels.cs
    Assert-Exit 'game adapter'
    function Invoke-TestBuild([string]$project, [string]$name, [string[]]$options = @(), [switch]$Failure) {
        $log = "$root\$name.log"
        # The snapshots live beneath ILBackport's .git. Use their own commit IDs
        # so an unrelated commit in the outer repository cannot change the IL.
        $revision = if ($project -eq $logic) { 'ece340515f2eb1c4609591e629e59a656b3f8e77' } else { $sha }
        dotnet build $project --no-restore -c Release -p:EnableSourceControlManagerQueries=false "-p:SourceRevisionId=$revision" @options *> $log
        $code=$LASTEXITCODE
        Get-Content $log | Where-Object {$_ -match 'ILBackport (converting|cached|error)'}
        if (($code -ne 0) -ne $Failure.IsPresent) {
            Get-Content $log -Tail 12
            throw "Unexpected exit code $code on $name"
        }
    }
    Invoke-TestBuild $direct modern-dx @('-p:TestModernOnly=true')
    Invoke-TestBuild $logic modern-game @('-p:TestModernOnly=true')
    if ((Test-Path $downCore) -or (Test-Path $downDx) -or (Test-Path $downGame)) {throw 'Opt-out wrote legacy outputs'}
    $initial = (Get-FileHash -LiteralPath $modernFiles).Hash
    Invoke-TestBuild $direct first-dx
    Invoke-TestBuild $logic first-game
    Invoke-TestBuild $direct cached-dx
    Invoke-TestBuild $logic cached-game
    function Assert-Count([string]$log, [string]$pattern, [int]$count) {
        if (@(Select-String -LiteralPath "$root\$log.log" -Pattern $pattern).Count -ne $count) {
            throw "Expected $count occurrences of $pattern in $log"
        }
    }
    Assert-Count first-dx 'ILBackport converting' 2
    Assert-Count first-game 'ILBackport converting' 1
    Assert-Count cached-dx 'ILBackport cached' 2
    Assert-Count cached-game 'ILBackport cached' 1
    function Assert-Modern {
        if ((($initial -join ',') -ne ((Get-FileHash -LiteralPath $modernFiles).Hash -join ','))) {
            throw 'Original net10.0 assemblies changed'
        }
    }
    Assert-Modern
    Write-Host "PASS current net10.0 and net10.0-windows assemblies unchanged, all three cache hits"
    Move-Item -LiteralPath "$adapters\Levels.dll" -Destination "$adapters\missing.dll"
    Invoke-TestBuild $logic missing-adapter -Failure
    if ((Test-Path "$downGame\Flipside.Game.dll") -or (Test-Path "$downGame\build.json")) {throw 'Missing adapter still published'}
    Copy-Item -LiteralPath $modernGame -Destination "$adapters\Levels.dll"
    Invoke-TestBuild $logic wrong-adapter -Failure
    if (!(Select-String -LiteralPath "$root\wrong-adapter.log" -SimpleMatch -Pattern 'Expected a matching CLR 2 support assembly')) {
        throw 'Did not reject an incompatible support assembly'
    }
    Move-Item -LiteralPath "$adapters\missing.dll" -Destination "$adapters\Levels.dll" -Force
    Invoke-TestBuild $logic repaired-adapter
    Assert-Count repaired-adapter 'ILBackport converting' 1
    Write-Host 'PASS external adapters required and checked'
    $bad = "$root\unsupported.json"
    '{"Target":"net35","References":["WindEngine","ILBackport.Desktop"]}' | Set-Content $bad
    Invoke-TestBuild $direct design @('-p:DesignTimeBuild=true', '-t:ILBackportConvert', "-p:ILBackportProfile=$bad")
    Assert-Count design 'ILBackport (cached|converting)' 0

    # The local package cache belongs only to this trial.
    $config = "$adapters\d3d9.json"
    Add-Content $config ' '
    Invoke-TestBuild $direct profile
    Assert-Count profile 'ILBackport converting' 1
    Assert-Count profile 'ILBackport cached' 1
    $toolConfig = "$pkg\tools\net10.0\ILBackport.runtimeconfig.json"
    Add-Content $toolConfig ' '
    Invoke-TestBuild $direct tool
    Assert-Count tool 'ILBackport converting' 2
    Invoke-TestBuild $logic tool-game
    Assert-Count tool-game 'ILBackport converting' 1
    $gameFile = "$game\src\Flipside.Game\IncrementalTest.cs"
    'internal sealed class IncrementalTest {}' | Set-Content $gameFile
    Invoke-TestBuild $logic altered
    Assert-Count altered 'ILBackport converting' 1
    if ((Get-FileHash $modernGame).Hash -eq $initial[2]) {throw 'Test failed to change input IL'}
    Remove-Item -LiteralPath $gameFile
    Invoke-TestBuild $logic restored
    Assert-Count restored 'ILBackport converting' 1
    Assert-Modern
    Write-Host 'PASS design time skip and profile, tool and IL changes'

    # Make the paired legacy Core stale without touching the original modern directory.
    $dll = "$downDx\WindEngine.Graphics.Direct3D9.dll"
    $legacyCore = "$downCore\WindEngine.dll"
    [IO.File]::AppendAllText($legacyCore,'changed')
    Invoke-TestBuild $direct stale @('-p:BuildProjectReferences=false') -Failure
    if ((Test-Path $dll) -or (Test-Path "$downDx\build.json")) {throw 'Stale output still published'}
    if (!(Select-String -LiteralPath "$root\stale.log" -SimpleMatch 'stale net35 dependency')) { throw 'Did not detect outdated dependency' }
    Invoke-TestBuild $direct recovered
    Assert-Count recovered 'ILBackport converting' 2
    Remove-Item -LiteralPath "$downDx\ILBackport.Desktop.dll"
    Invoke-TestBuild $direct repaired
    Assert-Count repaired 'ILBackport converting' 1

    # Real unsupported IL must cause a nonzero MSBuild result and no published DLL.
    Invoke-TestBuild $direct rejected @('-p:BuildProjectReferences=false', "-p:ILBackportProfile=$bad") -Failure
    if ((Test-Path $dll) -or (Test-Path "$downDx\build.json")) {throw 'Unsupported conversion left old output'}
    if (!(Select-String -LiteralPath "$downDx\WindEngine.Graphics.Direct3D9.dll.report.json" -SimpleMatch -Pattern 'calli in')) {throw 'Missing calli diagnostic'}
    Invoke-TestBuild $direct final
    Assert-Count final 'ILBackport converting' 1
    Assert-Modern
    Write-Host 'PASS stale dependency, missing output and unsupported IL'

    # No modern project reference in the CLR 2 hosts.
    Test-Render $modernDx $downDx $root
    $games = (New-Item -ItemType Directory -Path "$root\logic35").FullName
    Copy-Item "$downGame\*.dll" $games
    Copy-Item "$game\assets\levels" $games -Recurse
    dotnet $csc @common /unsafe- "/r:$games\Legacy.dll" "/r:$games\Levels.dll" "/r:$games\Flipside.Game.dll" "/out:$games\Replay.exe" tests\Replay.cs
    Assert-Exit 'game host'
    & "$games\Replay.exe" 180 1 1 *> "$root\game35.log"
    Assert-Exit 'game replay'
    if (!(Select-String -LiteralPath "$root\game35.log" -SimpleMatch -Pattern 'Replay CLR 2.0.50727')) { throw 'Not CLR 2' }
    Write-Host "PASS ILBackport.Build $version + Flipside.Game on CLR 2 in $root"
} finally { Pop-Location }
