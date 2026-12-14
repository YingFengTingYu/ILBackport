param(
    [ValidateSet('wp7','net35')][string]$Target = 'wp7',
    [string]$WindEngine = "$PSScriptRoot\..\WindEngine",
    [string]$PhoneRefs = "$PSScriptRoot\out\sdk\refs",
    [string]$Output,
    [switch]$PngOnly,
    [switch]$IncludeZstd,
    [switch]$SkipAudio,
    [switch]$SkipOutlineAdapter,
    [switch]$PackageRuntime,
    [switch]$All,
    [string]$Converter = "$PSScriptRoot/src/bin/Release/net10.0/ILBackport.dll",
    [string]$EngineAssets
)
# Run after building the compiler, Legacy.dll, and the net10.0 engine.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    if ($Target -eq 'wp7') {
        $core = $refs = (Resolve-Path $PhoneRefs).Path
        $out = "$PSScriptRoot\out\wp7"
    } else {
        $core = "$env:WINDIR\Microsoft.NET\Framework\v2.0.50727"
        $refs = "$([Environment]::GetFolderPath('ProgramFilesX86'))\Reference Assemblies\Microsoft\Framework\v3.5"
        $out = "$PSScriptRoot\out\win35"
    }
    $tool = (Resolve-Path -LiteralPath $Converter).Path
    if ($Output) { $out = (Resolve-Path $Output).Path }
    function Convert-Dependency([string]$InputPath, [string]$Destination, [hashtable]$Profile) {
        $config = Join-Path $Destination ([IO.Path]::GetFileNameWithoutExtension($InputPath) + '.json')
        $Profile | ConvertTo-Json -Depth 6 | Set-Content $config
        dotnet $tool $InputPath $Destination $core $refs $config
        if ($LASTEXITCODE) { throw "Conversion failed for $InputPath" }
    }

    if (!$PngOnly -or $IncludeZstd) {
        dotnet build ports/Zstd -c Release -p:NuGetAudit=false
        if ($LASTEXITCODE) { throw 'Zstandard decoder build failed' }
        $zstd = Get-Content "profiles/$Target.json" -Raw | ConvertFrom-Json -AsHashtable
        $zstd.CompatibleOnly = $false
        Convert-Dependency "ports/Zstd/bin/Release/net10.0/ILBackport.Zstd.dll" $out $zstd
    }

    # Compile the managed PNG implementation against the modern dependencies.
    # Resolve each real runtime asset from NuGet's result, then lower in dependency order.
    dotnet build ports/Png -c Release
    if ($LASTEXITCODE) { throw 'PNG build failed' }
    $png = Get-Content "ports/Png/obj/project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
    if ($PackageRuntime) {
        if ($Target -ne 'wp7' -or !$SkipAudio -or !$SkipOutlineAdapter) { throw 'Expected the phone runtime subset' }
        dotnet restore ports/Phone/Inputs.csproj
        if ($LASTEXITCODE) { throw 'Could not restore the phone runtime inputs' }
        $EngineAssets = "$PSScriptRoot/ports/Phone/obj/project.assets.json"
    }
    if (!$EngineAssets) { $EngineAssets = "$WindEngine\src\WindEngine\obj\project.assets.json" }
    $assets = Get-Content -LiteralPath $EngineAssets -Raw | ConvertFrom-Json -AsHashtable
    $packages = $assets.targets['net10.0']
    $imageKey = $packages.Keys | Where-Object { $_ -like 'StbImageSharp/*' }
    if (!$imageKey -or !$png.targets['net10.0'].ContainsKey($imageKey)) { throw 'PNG and WindEngine must reference the same StbImageSharp version' }
    foreach ($key in 'SharpZipLib/1.4.2', $imageKey) {
        $lib = $png.targets['net10.0'][$key].runtime.Keys | Select-Object -First 1
        $source = $png.packageFolders.Keys | ForEach-Object {
            Join-Path $_ $png.libraries[$key].path $lib
        } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        if (!$source) { throw "Missing package asset $key/$lib" }
        $profile = Get-Content "profiles/$Target.json" -Raw | ConvertFrom-Json -AsHashtable
        $profile.CompatibleOnly = $false
        $profile.UnsignedCopy = $true
        $profile.OmitMembers = @{}
        if ($key -eq $imageKey) {
            $profile.Include = @('StbImageSharp.ImageResult')
            $profile.OmitMembers['StbImageSharp.ImageResult'] = @('FromResult','FromStream','FromMemory','AnimatedGifFramesFromStream')
        } else {
            $profile.Include = @('ICSharpCode.SharpZipLib.Zip.Compression.Inflater')
            if ($Target -eq 'wp7') {
                foreach ($name in 'SharpZipBaseException','StreamDecodingException','ValueOutOfRangeException') {
                    $type = "ICSharpCode.SharpZipLib.$name"
                    $profile.OmitMembers[$type] = @("System.Void ${type}::.ctor(System.Runtime.Serialization.SerializationInfo,System.Runtime.Serialization.StreamingContext)")
                }
            }
        }
        Write-Host "$key $lib"
        Convert-Dependency $source $out $profile
    }
    $profile = Get-Content "profiles/$Target.json" -Raw | ConvertFrom-Json -AsHashtable
    $profile.CompatibleOnly = $false
    $profile.References = @('ICSharpCode.SharpZipLib','StbImageSharp')
    Convert-Dependency "ports/Png/bin/Release/net10.0/ILBackport.Png.dll" $out $profile
    Copy-Item ports/Png/LICENSE.SharpZipLib.txt $out -Force
    if (!$PackageRuntime) {
        Copy-Item "$WindEngine\licenses\components\StbImageSharp\stb-LICENSE.txt" "$out\LICENSE.StbImageSharp.txt" -Force
        Copy-Item "$WindEngine\licenses\components\StbImageSharp\README.md" "$out\StbImageSharp.md" -Force
    }
    if ($PngOnly) { return }
    $fontKey = $packages.Keys | Where-Object { $_ -like 'StbTrueTypeSharp/*' }
    if (!$fontKey) { throw 'Missing StbTrueTypeSharp input' }
    $fontLib = $packages[$fontKey].runtime.Keys | Select-Object -First 1
    $fontSource = $assets.packageFolders.Keys | ForEach-Object {
        Join-Path $_ $assets.libraries[$fontKey].path $fontLib
    } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (!$fontSource) { throw "Missing package asset $fontKey/$fontLib" }
    $profile = Get-Content "profiles/$Target.json" -Raw | ConvertFrom-Json -AsHashtable
    $profile.CompatibleOnly = $false
    $profile.UnsignedCopy = $true
    $profile.PointerSubset = Get-Content profiles/truetype.json -Raw | ConvertFrom-Json -AsHashtable
    Write-Host "$fontKey $fontLib"
    Convert-Dependency $fontSource $out $profile
    if (!$SkipOutlineAdapter) {
        $csc = "$env:ProgramFiles\dotnet\sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
        dotnet $csc /nologo /noconfig /nostdlib /unsafe- /optimize+ /target:library "/out:$out\ILBackport.Outlines.dll" `
            "/r:$core\mscorlib.dll" "/r:$core\System.dll" "/r:$refs\System.Core.dll" "/r:$out\Legacy.dll" `
            "/r:$out\StbTrueTypeSharp.dll" ports\Outlines\StbOutlines.cs
        if ($LASTEXITCODE) { throw 'Could not compile the outline adapter' }
    }
    if (!$PackageRuntime) {
        Copy-Item "$WindEngine\licenses\components\StbTrueTypeSharp\stb-LICENSE.txt" "$out\LICENSE.StbTrueTypeSharp.txt" -Force
        Copy-Item "$WindEngine\licenses\components\StbTrueTypeSharp\README.md" "$out\StbTrueTypeSharp.md" -Force
    }
    if ($SkipAudio) { return }
    $partial = "$out\partial"
    if ($All) {
        $null = New-Item -Type Directory -Force $partial
        Copy-Item "$out\Legacy.dll" $partial -Force
    }
    if (!($packages.Keys -like 'NLayer/*')) { throw 'Missing NLayer input' }
    foreach ($key in $packages.Keys) {
        $audio = $key -like 'NLayer/*'
        if (!$audio -and !$All) { continue }
        $dest = if ($audio) { $out } else { $partial }
        $profile = Get-Content "profiles/$Target.json" -Raw | ConvertFrom-Json -AsHashtable
        $profile.UnsignedCopy = $true
        $profile.CompatibleOnly = !$audio
        if ($audio) {
            # ReadSamplesImpl only reads the projected source. Its two public
            # callers write directly through a temporary in a single call.
            $profile.CopyCasts = @('NLayer.MpegFile::ReadSamplesImpl')
            $profile.WriteBackCasts = @('NLayer.MpegFile::ReadSamples','NLayer.MpegFrameDecoder::DecodeFrame')
        }
        foreach ($lib in $packages[$key].runtime.Keys) {
            if (!$lib.EndsWith('.dll')) { continue }
            $inputFile = $assets.packageFolders.Keys | ForEach-Object {
                Join-Path $_ $assets.libraries[$key].path $lib
            } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
            if (!$inputFile) { throw "Missing package asset $key/$lib" }
            Write-Host "$key $lib"
            Convert-Dependency $inputFile $dest $profile
        }
    }
    Copy-Item "$WindEngine\licenses\components\NLayer\LICENSE.NLayer.txt" $out -Force
} finally { Pop-Location }
