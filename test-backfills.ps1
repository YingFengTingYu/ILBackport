$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    $root = (New-Item -Type Directory "out/backfills-$([guid]::NewGuid())").FullName
    "Evidence $root"
    $modern = (Get-ChildItem "$env:ProgramFiles/dotnet/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0" -Directory | Select-Object -Last 1).FullName
    $csc = "$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
    $flags = @($csc,'/nologo','/nostdlib','/noconfig','/optimize+','/unsafe-')
    $fx = "$env:WINDIR/Microsoft.NET/Framework/v2.0.50727"
    'class Runner { static int Main() => System.Environment.Version.Major == 2 ? Backfills.Main() : 2; }' | Set-Content "$root/Runner.cs"
    $refs = @(Get-ChildItem "$modern/*.dll" | ForEach-Object { "/r:$($_.FullName)" })
    foreach ($mode in 'safe','native') {
        $dest = "$root/$mode"
        dotnet @flags @refs "/define:$($mode.ToUpperInvariant())" "/out:$root/Backfills.exe" tests/native/Backfills.cs
        if ($LASTEXITCODE) { throw 'compile' }
        '{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}' | Set-Content "$root/Backfills.runtimeconfig.json"
        dotnet "$root/Backfills.exe"
        if ($LASTEXITCODE) { throw 'baseline' }
        & ./convert.ps1 "$root/Backfills.exe" $dest net35 -AllowUnsafe:($mode -eq 'native')
        foreach ($arch in 'x86','x64') {
            dotnet @flags "/platform:$arch" "/r:$fx/mscorlib.dll" "/r:$dest/Backfills.exe" "/out:$dest/$arch.exe" "$root/Runner.cs"
            if ($LASTEXITCODE) { throw 'host' }
            & "$dest/$arch.exe"
            if ($LASTEXITCODE) { throw "Failed $mode $arch CLR 2" }
        }
    }
} finally { Pop-Location }
