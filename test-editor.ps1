param([string]$WindEngine = "$PSScriptRoot\..\WindEngine", [string]$PhoneRefs = "$PSScriptRoot\out\sdk\refs", [switch]$SkipBuild, [switch]$Content)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    if (!$SkipBuild) { & ./build-editor.ps1 -WindEngine $WindEngine -PhoneRefs $PhoneRefs }
    $variant = if ($Content) { '-content' } else { '' }
    $raw = "$PSScriptRoot\out\editor-modern\wind-assets"
    $current = "$PSScriptRoot\out\editor$variant-modern"
    $desktop = "$PSScriptRoot\out\editor${variant}35"
    $phone = "$PSScriptRoot\out\editor-rebound-$([guid]::NewGuid())"
    [IO.Compression.ZipFile]::ExtractToDirectory("$PSScriptRoot\out\WindEditor$variant-wp71.xap",$phone)
    $manifest = [xml](Get-Content "$phone\AppManifest.xml" -Raw)
    $parts = @($manifest.Deployment.'Deployment.Parts'.AssemblyPart | ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_.Source) })
    $wp = (Resolve-Path $PhoneRefs).Path
    dotnet src/bin/Release/net10.0/ILBackport.dll verify $phone $wp @parts
    if ($LASTEXITCODE) { throw 'WP7 package verification failed' }
    $assemblies = @($parts | Where-Object { $_ -notin 'WindEditor','WindEngine.Platforms.WP7' })
    & ./rebind-phone.ps1 -Out $phone -Assemblies $assemblies
    $fx = "$env:WINDIR\Microsoft.NET\Framework\v2.0.50727"
    $ref = "$([Environment]::GetFolderPath('ProgramFilesX86'))\Reference Assemblies\Microsoft\Framework\v3.5"
    $csc = "$env:ProgramFiles\dotnet\sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
    $pv = Get-ChildItem "$([Environment]::GetFolderPath('ProgramFilesX86'))\Microsoft SDKs\Windows" -Recurse -Filter PEVerify.exe -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1
    $modern = (Get-ChildItem "$env:ProgramFiles\dotnet\packs\Microsoft.NETCore.App.Ref\10.*\ref\net10.0" -Directory | Select-Object -Last 1).FullName
    $expectedFiles = @('editor.catalog','editor.catalog.files','engine.catalog','engine.catalog.files') + @(Get-Content "$raw\*.catalog.files" | Sort-Object -Unique)
    foreach ($folder in $current,$desktop,$phone) {
        if (Get-ChildItem $folder -File -Recurse -Include '*.ttf','*.ttc','*.otf') { throw "Loose font in $folder" }
        if ($Content) {
            if (Test-Path "$folder\wind-assets") { throw 'Unexpected directory fallback' }
            if ((Get-FileHash "$folder\Game.content").Hash -ne (Get-FileHash "$current\Game.content").Hash) { throw 'Archive mismatch' }
            continue
        }
        if (Test-Path "$folder\Game.content") { throw 'Unexpected archive in directory build' }
        $files = @(Get-ChildItem "$folder\wind-assets" -Recurse -File)
        if (Compare-Object $expectedFiles $files.Name -CaseSensitive) { throw "Asset inventory mismatch in $folder" }
        foreach ($file in $files) {
            $hash = (Get-FileHash $file.FullName).Hash
            if ($file.Extension -eq '.bundle' -and $file.BaseName -cne $hash.ToLowerInvariant()) { throw "Invalid bundle hash $file" }
            if ($folder -eq $current) { Write-Host "$($file.Name) SHA256 $hash" }
            elseif ($hash -ne (Get-FileHash "$current\wind-assets\$($file.Name)").Hash) { throw "Changed file $file" }
        }
    }
    $fixtures = "$PSScriptRoot\out\editor-tests-$([guid]::NewGuid())"
    $null = New-Item -Type Directory $fixtures
    Copy-Item "$current\WindEngine.dll","$current\ZstdSharp.dll",'ports/Zstd/bin/Release/net10.0/ILBackport.Zstd.dll' $fixtures
    $refs = @('System.Runtime','System.Console','System.Collections','System.Memory','System.Numerics.Vectors','System.Security.Cryptography') | ForEach-Object { "/r:$modern\$_.dll" }
    dotnet $csc /nologo /noconfig /nostdlib /unsafe- /optimize+ @refs "/r:$fixtures\WindEngine.dll" "/r:$fixtures\ZstdSharp.dll" "/r:$fixtures\ILBackport.Zstd.dll" "/out:$fixtures\Frames.dll" tests/protocol/Frames.cs
    if ($LASTEXITCODE) { throw 'Frame probe compilation failed' }
    dotnet exec --runtimeconfig "$current\Probe.runtimeconfig.json" "$fixtures\Frames.dll" "$raw"
    if ($LASTEXITCODE) { throw 'Frame probe failed' }
    $baseline = @(dotnet "$current\Probe.dll" "$current\frames.bin")
    if ($LASTEXITCODE -or $baseline[0] -notlike 'CLR 10.*') { throw 'Modern probe failed' }
    $baseline
    if ($Content) {
        $expected = @($expectedFiles | Where-Object { $_ -notlike '*.files' } | ForEach-Object {
            "archive $_ $((Get-FileHash -LiteralPath (Join-Path $raw $_)).Hash)"
        })
        if (Compare-Object $expected @($baseline | Where-Object { $_ -like 'archive *' }) -CaseSensitive) {
            throw 'Content archive differs from the original WindPack entries'
        }
    }
    $hash = (Get-FileHash "$current\frames.bin").Hash
    foreach ($folder in $desktop,$phone) {
        dotnet $csc /nologo /noconfig /nostdlib /unsafe- /optimize+ "/r:$fx\mscorlib.dll" "/r:$fx\System.dll" "/r:$ref\System.Core.dll" `
            "/r:$folder\WindEngine.dll" "/r:$folder\Legacy.dll" "/r:$folder\EditorAssets.dll" "/r:$folder\WindEngine.FontSmoke.dll" "/out:$folder\Probe.exe" editor/Probe.cs editor/ResourceAudit.cs
        if ($LASTEXITCODE) { throw 'CLR 2 probe compilation failed' }
        if ($pv) {
            $verify = @($assemblies | ForEach-Object { "$_.dll" }) + 'Probe.exe'
            if ($folder -eq $desktop) { $verify += 'WindEditor.exe' }
            foreach ($file in $verify) {
                & $pv.FullName "$folder\$file" /nologo
                if ($LASTEXITCODE) { throw "PEVerify failed on $file" }
            }
        }
        Push-Location $folder
        try {
            $actual = @(& .\Probe.exe frames.bin)
            if ($LASTEXITCODE -or $actual[0] -notlike 'CLR 2.*') { throw "Probe failed in $folder" }
            $actual
            # The software cache policy differs. Exclude only its capacity
            # from this comparison. Pixel bytes and all layout data stay exact.
            $expectedState = ($baseline[1..($baseline.Count-1)] -join '|') -creplace ' atlas=\d+ ', ' '
            $actualState = ($actual[1..($actual.Count-1)] -join '|') -creplace ' atlas=\d+ ', ' '
            if ($expectedState -cne $actualState) { throw 'Layout or editing mismatch' }
            $frames = @($actual | Where-Object { $_ -cmatch '^caret=.* atlas=(\d+) ' -and [long]$Matches[1] -le 4MB })
            if ($frames.Count -ne 5) { throw 'Expected five compact atlas frames within 4 MiB' }
            if ((Get-FileHash frames.bin).Hash -ne $hash) { throw "Pixel mismatch in $folder" }
            Write-Host "Desktop CLR heap sample in $folder"
            & .\Probe.exe --heap
            if ($LASTEXITCODE) { throw "Heap sample failed in $folder" }
        } finally { Pop-Location }
    }
    Write-Host "PASS .NET 10 / CLR 2 / WP7 IL rebound to CLR 2, editor SHA256 $hash"
    $process = Start-Process -FilePath "$desktop\WindEditor.exe" -WorkingDirectory $desktop -ArgumentList '--smoke' -PassThru -WindowStyle Hidden
    if (!$process.WaitForExit(60000)) { $process.Kill(); throw 'Window test timed out' }
    if ($process.ExitCode) { Get-Content "$desktop\WindEditor-error.txt"; throw 'Window verification failed' }
    Get-Content "$desktop\window.txt"

    if ($Content) {
        Write-Host 'PASS portable Game.content and content-only WP7 XAP'
        return
    }
    # A catalog without its declared bundle must not find a fallback font or table.
    $negative = "$fixtures\missing"
    $null = New-Item -Type Directory "$negative\wind-assets"
    Copy-Item "$desktop\*.dll","$desktop\Probe.exe" $negative
    Copy-Item "$desktop\wind-assets\*.catalog" "$negative\wind-assets"
    Push-Location $negative
    try {
        $result = @(& .\Probe.exe invalid.bin 2>&1)
        if (!$LASTEXITCODE -or "$result" -notmatch 'FileNotFoundException' -or "$result" -notmatch '\.bundle') { throw "Missing bundle check failed: $result" }
        Write-Host 'PASS missing bundle fails at resource load'
    } finally { Pop-Location }

    # These separate bitmap codec fixtures are never installed with the UI.
    foreach ($file in 'TiffStrikes','TiffFaxStrikes') {
        [IO.Compression.ZipFile]::ExtractToDirectory("$WindEngine\tests\WindEngine.Tests\Fixtures\text\$file.zip","$fixtures\$file",$true)
    }
    foreach ($folder in $current,$desktop,$phone) {
        $flags = @($csc,'/nologo','/noconfig','/nostdlib','/unsafe-','/optimize+','/langversion:12',"/r:$folder\WindEngine.dll")
        $argsForTest = @("$folder\strikes.bin","$fixtures\TiffStrikes","$fixtures\TiffFaxStrikes","$WindEngine\tests\WindEngine.Tests\Fixtures\text")
        if ($folder -eq $current) {
            dotnet @flags "/r:$modern\System.Runtime.dll" "/r:$modern\System.Console.dll" "/r:$modern\System.Collections.dll" "/out:$folder\WindEngine.Tests.dll" tests/protocol/Strikes.cs
            if ($LASTEXITCODE) { throw 'Modern strike test failed to compile' }
            dotnet exec --runtimeconfig "$current\Probe.runtimeconfig.json" "$folder\WindEngine.Tests.dll" @argsForTest
        } else {
            dotnet @flags /define:LEGACY "/r:$fx\mscorlib.dll" "/r:$fx\System.dll" "/r:$ref\System.Core.dll" "/r:$folder\Legacy.dll" "/out:$folder\WindEngine.Tests.exe" tests/protocol/Strikes.cs
            if ($LASTEXITCODE) { throw 'Legacy strike test failed to compile' }
            & "$folder\WindEngine.Tests.exe" @argsForTest
        }
        if ($LASTEXITCODE -or (Get-FileHash "$current\strikes.bin").Hash -ne (Get-FileHash "$folder\strikes.bin").Hash) { throw "Bitmap or CFF2 mismatch in $folder" }
        if ($folder -eq $current) { continue }
        # The final COLR gradients involve floating point color conversion. Allow
        # a single rounding step on at most one channel in this 160 x 80 image.
        $expected = [IO.File]::ReadAllBytes("$current\strikes.bin.colr")
        $rendered = [IO.File]::ReadAllBytes("$folder\strikes.bin.colr")
        if ($expected.Length -ne 160*80*4 -or $rendered.Length -ne $expected.Length) { throw 'Wrong COLR frame size' }
        $changes = 0
        for ($i=0; $i -lt $expected.Length; $i++) {
            if ($expected[$i] -eq $rendered[$i]) { continue }
            $changes++
            if ($changes -gt 1 -or [math]::Abs([int]$expected[$i]-[int]$rendered[$i]) -gt 1) { throw "COLR difference at $i in $folder" }
            Write-Host "COLR byte $i of $($expected.Length) differs by one ($($expected[$i]) vs $($rendered[$i]))"
        }
    }
} finally { Pop-Location }
