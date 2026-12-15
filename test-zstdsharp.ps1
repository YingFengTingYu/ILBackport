$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    function Invoke-ZstdCheck([string[]]$Arguments) {
        dotnet @Arguments
        if ($LASTEXITCODE) { throw "dotnet failed $Arguments" }
    }
    $root = (New-Item -Type Directory "out/zstdsharp-$([guid]::NewGuid())").FullName
    "Evidence $root"
    $modern = (New-Item -Type Directory "$root/modern").FullName
    $dest = (New-Item -Type Directory "$root/net35").FullName
    $cache = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$env:USERPROFILE/.nuget/packages" }
    $lib = "$cache/zstdsharp.port/0.8.8/lib"
    $fx = "$env:WINDIR/Microsoft.NET/Framework/v2.0.50727"
    $ref = "${env:ProgramFiles(x86)}/Reference Assemblies/Microsoft/Framework/v3.5"
    $tool = 'src/bin/Release/net10.0/ILBackport.dll'
    $csc = "$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
    $flags = @($csc,'/nologo','/nostdlib','/noconfig','/optimize+')
    $old = $flags + @("/r:$fx/mscorlib.dll","/r:$fx/System.dll","/r:$fx/System.Xml.dll","/r:$ref/System.Core.dll","/r:$ref/System.Xml.Linq.dll")
    $net10 = (Get-ChildItem "$env:ProgramFiles/dotnet/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0" -Directory | Select-Object -Last 1).FullName
    $refs = @(Get-ChildItem "$net10/*.dll" | ForEach-Object { "/r:$($_.FullName)" })
    Copy-Item "$lib/net9.0/ZstdSharp.dll" $modern
    Invoke-ZstdCheck ($flags + $refs + @("/r:$modern/ZstdSharp.dll","/out:$modern/Check.exe",'tests/native/Zstd.cs'))
    '{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}' | Set-Content "$modern/Check.runtimeconfig.json"
    Invoke-ZstdCheck @("$modern/Check.exe","$root/net10",'10','write')
    Invoke-ZstdCheck @('build','src','-c','Release')
    Invoke-ZstdCheck ($old + @('/target:library','/unsafe+','/define:NATIVE_SPANS',"/out:$dest/Legacy.dll") + (Get-ChildItem runtime/*.cs).FullName)
    Invoke-ZstdCheck @($tool,"$lib/net462/ZstdSharp.dll",$dest,$fx,$ref,'profiles/zstdsharp.net35.json')
    $report = Get-Content "$dest/ZstdSharp.dll.report.json" -Raw | ConvertFrom-Json -AsHashtable
    if ($report.Blocked.Count -or $report.OmittedMembers.Count -or $report.MethodRoots.Count -or $report.NoOptimization.Count -ne 1) {
        throw 'Expected the full library with a single JIT exception'
    }
    foreach ($arch in 'x86','x64') {
        Invoke-ZstdCheck ($old + @("/platform:$arch","/r:$dest/Legacy.dll","/r:$dest/ZstdSharp.dll","/out:$dest/$arch.exe",'tests/native/Zstd.cs'))
        & "$dest/$arch.exe" "$root/net10" 2 read
        if ($LASTEXITCODE) { throw "$arch decode failed" }
        & "$dest/$arch.exe" "$root/$arch" 2 write
        if ($LASTEXITCODE) { throw "$arch encode failed" }
        Invoke-ZstdCheck @("$modern/Check.exe","$root/$arch",'10','read')
    }
    $stale = Get-Content profiles/zstdsharp.net35.json -Raw | ConvertFrom-Json
    $stale.NoOptimization = @('Missing')
    $stale | ConvertTo-Json | Set-Content "$root/stale.json"
    dotnet $tool "$lib/net462/ZstdSharp.dll" $dest $fx $ref "$root/stale.json" *> "$root/stale.log"
    if (!$LASTEXITCODE -or !(Select-String -Path "$root/stale.log" -Pattern 'Expected one NoOptimization body')) { throw 'Missing stale profile error' }
    'PASS original ZstdSharp net9.0 and converted net462 cross-decode'
} finally { Pop-Location }
