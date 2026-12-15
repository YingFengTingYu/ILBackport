$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    $root = (New-Item -Type Directory "out/guards-$([guid]::NewGuid())").FullName
    $dest = (New-Item -Type Directory "$root/net35").FullName
    "Evidence $root"
    $fx = "$env:WINDIR/Microsoft.NET/Framework/v2.0.50727"
    $ref = "${env:ProgramFiles(x86)}/Reference Assemblies/Microsoft/Framework/v3.5"
    $tool = 'src/bin/Release/net10.0/ILBackport.dll'
    $csc = "$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
    $flags = @($csc,'/nologo','/nostdlib','/noconfig','/optimize+','/unsafe+')
    $old = $flags + @("/r:$fx/mscorlib.dll","/r:$fx/System.dll","/r:$fx/System.Xml.dll","/r:$ref/System.Core.dll","/r:$ref/System.Xml.Linq.dll")
    $net10 = (Get-ChildItem "$env:ProgramFiles/dotnet/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0" -Directory | Select-Object -Last 1).FullName
    $refs = @(Get-ChildItem "$net10/*.dll" | ForEach-Object { "/r:$($_.FullName)" })
    dotnet build src -c Release
    if ($LASTEXITCODE) { throw 'compiler' }
    dotnet @old /target:library /define:NATIVE_SPANS "/out:$dest/Legacy.dll" (Get-ChildItem runtime/*.cs).FullName
    if ($LASTEXITCODE) { throw 'runtime' }
    '{"Target":"net35","PruneIntrinsicHelpers":true}' | Set-Content "$root/profile.json"
    dotnet @flags @refs "/out:$root/Guard.exe" tests/native/HardwareGuards.cs
    if ($LASTEXITCODE) { throw 'fixture' }
    dotnet $tool "$root/Guard.exe" $dest $fx $ref net35
    if (!$LASTEXITCODE -or (Test-Path "$dest/Guard.exe")) { throw 'Must opt in to removing private helpers' }
    dotnet $tool "$root/Guard.exe" $dest $fx $ref "$root/profile.json"
    if ($LASTEXITCODE) { throw 'guard folding' }
    $r = Get-Content "$dest/Guard.exe.report.json" -Raw | ConvertFrom-Json -AsHashtable
    if (!$r.HardwareGuards.Forwarders -or $r.OmittedMembers.Count -ne 1 -or $r.OmittedMembers[0] -notlike '*::Simd(*)') {
        throw 'Unexpected optimization report'
    }
    'class Runner { static int Main(string[] args) => GuardTest.Main(args); }' | Set-Content "$root/Runner.cs"
    foreach ($arch in 'x86','x64') {
        dotnet @old "/platform:$arch" "/r:$dest/Guard.exe" "/out:$dest/$arch.exe" "$root/Runner.cs"
        if ($LASTEXITCODE) { throw 'host' }
        & "$dest/$arch.exe"
        if ($LASTEXITCODE) { throw "Execution $arch failed $LASTEXITCODE" }
    }
    foreach ($mode in 'ESCAPE','MERGE','LOOP','ADDRESS') {
        dotnet @flags @refs /target:library "/define:$mode" "/out:$root/$mode.dll" tests/native/HardwareGuards.cs
        if ($LASTEXITCODE) { throw "Compile $mode" }
        dotnet $tool "$root/$mode.dll" $dest $fx $ref "$root/profile.json"
        if (!$LASTEXITCODE -or (Test-Path "$dest/$mode.dll") -or
            !(Select-String -LiteralPath "$dest/$mode.dll.report.json" -SimpleMatch 'Sse2::MoveMask')) {
            throw "Expected live SIMD to block $mode"
        }
    }
    'PASS reachable SIMD rejected for calls, joins, loop back edges and writable ref locals'

    dotnet @flags @refs "/out:$root/Owner.exe" tests/native/DetachedOwner.cs
    if ($LASTEXITCODE) { throw 'Compile owner' }
    dotnet $tool "$root/Owner.exe" $dest $fx $ref net35
    if ($LASTEXITCODE) { throw 'Full owner conversion' }
    & "$dest/Owner.exe"
    if ($LASTEXITCODE) { throw "Owner lifetime failure $LASTEXITCODE" }
    $port = @{ Target='net35'; Include=@('Loop'); OmitMembers=@{ Loop=@('get_Host','Attach') } }
    $port | ConvertTo-Json -Depth 5 | Set-Content "$root/partial.json"
    Copy-Item "$root/Owner.exe" "$root/Partial.exe"
    $log = dotnet $tool "$root/Partial.exe" $dest $fx $ref "$root/partial.json" 2>&1
    if (!$LASTEXITCODE -or (Test-Path "$dest/Partial.exe") -or "$log" -notmatch 'virtual slot') {
        throw "Expected rejection of incomplete ownership: $log"
    }
    'PASS full attached and detached disposal, exception filter and rejection of unsafe pruning'
} finally { Pop-Location }
