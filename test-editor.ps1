param([string]$WindEngine = "$PSScriptRoot\..\WindEngine", [string]$PhoneRefs = "$PSScriptRoot\out\sdk\refs", [switch]$SkipBuild)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    if (!$SkipBuild) { & ./build-editor.ps1 -WindEngine $WindEngine -PhoneRefs $PhoneRefs }
    $current = "$PSScriptRoot\out\editor-modern"
    $desktop = "$PSScriptRoot\out\editor35"
    $phone = "$PSScriptRoot\out\editor-rebound-$([guid]::NewGuid())"
    [IO.Compression.ZipFile]::ExtractToDirectory("$PSScriptRoot\out\WindEditor-wp71.xap",$phone)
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
    $baseline = @(dotnet "$current\Probe.dll" "$current\frames.bin")
    if ($LASTEXITCODE -or $baseline[0] -notlike 'CLR 10.*') { throw 'Modern probe failed' }
    $baseline
    $hash = (Get-FileHash "$current\frames.bin").Hash
    foreach ($folder in $desktop,$phone) {
        foreach ($font in Get-ChildItem "$current\fonts" -Filter '*.tt*') {
            if ((Get-FileHash $font.FullName).Hash -ne (Get-FileHash "$folder\fonts\$($font.Name)").Hash) { throw 'Font mismatch' }
        }
        dotnet $csc /nologo /noconfig /nostdlib /unsafe- /optimize+ "/r:$fx\mscorlib.dll" "/r:$fx\System.dll" "/r:$ref\System.Core.dll" `
            "/r:$folder\WindEngine.dll" "/r:$folder\Legacy.dll" "/r:$folder\EditorAssets.dll" "/r:$folder\WindEngine.FontSmoke.dll" "/out:$folder\Probe.exe" editor/Probe.cs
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
            if (($baseline[1..($baseline.Count-1)] -join '|') -cne ($actual[1..($actual.Count-1)] -join '|')) { throw 'Layout or editing mismatch' }
            if ((Get-FileHash frames.bin).Hash -ne $hash) { throw "Pixel mismatch in $folder" }
        } finally { Pop-Location }
    }
    Write-Host "PASS .NET 10 / CLR 2 / WP7 IL rebound to CLR 2, editor SHA256 $hash"
    $process = Start-Process -FilePath "$desktop\WindEditor.exe" -WorkingDirectory $desktop -ArgumentList '--smoke' -PassThru -WindowStyle Hidden
    if (!$process.WaitForExit(60000)) { $process.Kill(); throw 'Window test timed out' }
    if ($process.ExitCode) { Get-Content "$desktop\WindEditor-error.txt"; throw 'Window verification failed' }
    Get-Content "$desktop\window.txt"

    $modern = (Get-ChildItem "$env:ProgramFiles\dotnet\packs\Microsoft.NETCore.App.Ref\10.*\ref\net10.0" -Directory | Select-Object -Last 1).FullName
    foreach ($file in 'TiffStrikes','TiffFaxStrikes') {
        [IO.Compression.ZipFile]::ExtractToDirectory("$WindEngine\tests\WindEngine.Tests\Fixtures\text\$file.zip","$current\$file",$true)
    }
    foreach ($folder in $current,$desktop,$phone) {
        $flags = @($csc,'/nologo','/noconfig','/nostdlib','/unsafe-','/optimize+','/langversion:12',"/r:$folder\WindEngine.dll")
        $argsForTest = @("$folder\strikes.bin","$current\TiffStrikes","$current\TiffFaxStrikes","$WindEngine\tests\WindEngine.Tests\Fixtures\text")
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
