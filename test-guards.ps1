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

    $port = @{ Target='net35'; Include=@('Loop'); OmitMembers=@{ Loop=@('disposal-only:get_Host','Attach') } }
    $port | ConvertTo-Json -Depth 5 | Set-Content "$root/disposal.json"
    foreach ($mode in 'RETAIN','ESCAPE','PLAIN','DETACHED') {
        dotnet @flags @refs "/define:$mode" "/out:$root/$mode.exe" tests/native/DetachedOwner.cs
        if ($LASTEXITCODE) { throw "Compile $mode" }
        $profile = "$root/disposal.json"
        if ($mode -eq 'PLAIN') {
            $profile = "$root/plain.json"
            $port.OmitMembers.Loop = @('get_Host','Attach')
            $port | ConvertTo-Json -Depth 5 | Set-Content $profile
        }
        $log = dotnet $tool "$root/$mode.exe" $dest $fx $ref $profile 2>&1
        if ($mode -eq 'DETACHED') {
            if ($LASTEXITCODE) { throw "Conversion failed: $log" }
            & "$dest/$mode.exe"
            if ($LASTEXITCODE) { throw "Detached loop exited $LASTEXITCODE" }
        } else {
            $errorText = switch ($mode) {
                RETAIN { 'retained assignment' }
                ESCAPE { 'reference escapes' }
                PLAIN { 'virtual slot' }
            }
            if (!$LASTEXITCODE -or (Test-Path "$dest/$mode.exe") -or "$log" -notmatch $errorText) {
                throw "Unexpected $mode result: $log"
            }
        }
    }
    'PASS detached disposal and exception filter, rejecting retained writers, escapes and unqualified omission'
} finally { Pop-Location }
