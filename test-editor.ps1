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
    if ($process.ExitCode) { Get-Content "$desktop\error.txt"; throw 'Window verification failed' }
    Get-Content "$desktop\window.txt"
} finally { Pop-Location }
