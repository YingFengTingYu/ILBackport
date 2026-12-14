param(
    [ValidateSet('wp7','net35')][string]$Target = 'wp7',
    [string]$WindEngine = "$PSScriptRoot\..\WindEngine",
    [string]$PhoneRefs = "$PSScriptRoot\out\sdk\refs",
    [switch]$All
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
    $tool = 'src\bin\Release\net10.0\ILBackport.dll'
    $assets = Get-Content "$WindEngine\src\WindEngine\obj\project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
    $packages = $assets.targets['net10.0']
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
            $config = Join-Path $dest ([IO.Path]::GetFileNameWithoutExtension($lib) + '.json')
            $profile | ConvertTo-Json -Depth 6 | Set-Content $config
            Write-Host "$key $lib"
            dotnet $tool $inputFile $dest $core $refs $config
            if ($LASTEXITCODE) { throw "Conversion failed for $key" }
        }
    }
    Copy-Item "$WindEngine\licenses\components\NLayer\LICENSE.NLayer.txt" $out -Force
} finally { Pop-Location }
