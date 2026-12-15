param([string]$Core, [string]$PhoneRefs="$PSScriptRoot/out/sdk/refs")
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    $root = (New-Item -Type Directory "out/atc-$([guid]::NewGuid())").FullName
    "Evidence $root"
    if (!$Core) {
        dotnet build ../WindEngine/src/WindEngine -c Release -f net10.0 -p:NuGetAudit=false --artifacts-path "$root/engine"
        if ($LASTEXITCODE) { throw 'modern core' }
        $Core = "$root/engine/bin/WindEngine/release_net10.0/WindEngine.dll"
    }
    $Core = (Resolve-Path $Core).Path
    "Core input SHA256 $((Get-FileHash $Core).Hash)"
    $modern = (Get-ChildItem "$env:ProgramFiles/dotnet/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0" -Directory | Select-Object -Last 1).FullName
    $csc = "$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
    $flags = @($csc,'/nologo','/nostdlib','/noconfig','/optimize+','/unsafe-','tests/native/AtcHost.cs')
    $refs = @(Get-ChildItem "$modern/*.dll" | ForEach-Object { "/r:$($_.FullName)" })
    dotnet @flags @refs "/out:$root/Host.dll"
    if ($LASTEXITCODE) { throw 'compile' }
    '{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}' | Set-Content "$root/Host.runtimeconfig.json"
    dotnet "$root/Host.dll" $Core "$root/reference.rgba" 10
    if ($LASTEXITCODE -or (Get-Item "$root/reference.rgba").Length -ne 16384) { throw 'modern reference' }
    $expected = (Get-FileHash "$root/reference.rgba").Hash
    $fx = "$env:WINDIR/Microsoft.NET/Framework/v2.0.50727"
    foreach ($mode in 'safe','native','wp7') {
        $dest = "$root/$mode"
        $target = if ($mode -eq 'wp7') { 'wp7' } else { 'net35' }
        & ./convert.ps1 $Core $dest $target -AllowUnsafe:($mode -eq 'native') -PhoneRefs $PhoneRefs -Include WindEngine.Textures.Decoding.AtcDecoder
        Add-Type -Path src/bin/Release/net10.0/Mono.Cecil.dll
        $module = [Mono.Cecil.ModuleDefinition]::ReadModule("$dest/WindEngine.dll")
        try {
            $decoder = $module.GetType('WindEngine.Textures.Decoding.AtcDecoder')
            $method = $decoder.Methods | Where-Object Name -eq 'DecodeColor'
            $il = $method.Body.Instructions -join "`n"
            if ($mode -eq 'native') {
                if ($il -notmatch 'System.Void\*,System.Int32' -or $il -match 'RentInline') { throw 'Expected stack view' }
            } elseif ($il -notmatch 'RentInline' -or $il -notmatch 'ReturnInline' -or $il -notmatch 'stfld' -or
                $method.Body.ExceptionHandlers.Count -ne 1) { throw 'Expected protected borrowing and write-back' }
        } finally { $module.Dispose() }
        if ($mode -eq 'wp7') {
            dotnet src/bin/Release/net10.0/ILBackport.dll verify $dest $PhoneRefs Legacy WindEngine
            if ($LASTEXITCODE) { throw 'WP7 SDK' }
            continue
        }
        foreach ($arch in 'x86','x64') {
            dotnet @flags "/platform:$arch" "/r:$fx/mscorlib.dll" "/out:$dest/$arch.exe"
            if ($LASTEXITCODE) { throw 'host' }
            & "$dest/$arch.exe" "$dest/WindEngine.dll" "$dest/$arch.rgba" 2
            if ($LASTEXITCODE -or (Get-FileHash "$dest/$arch.rgba").Hash -ne $expected) { throw "ATC mismatch $mode $arch" }
            "PASS $mode $arch $expected"
        }
    }
} finally { Pop-Location }
