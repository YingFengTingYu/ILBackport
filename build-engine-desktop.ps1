[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Output,
    [string]$WindEngine="$PSScriptRoot/../WindEngine",
    [string]$Core
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (Test-Path $Output) { throw "Choose a fresh output directory for this experiment: $Output" }
$dest = [IO.Path]::GetFullPath($Output, $pwd.Path)
if ($Core) { $Core = (Resolve-Path $Core).Path }
Push-Location $PSScriptRoot
try {
    function Invoke-DesktopBuild([string[]]$Arguments) {
        dotnet @Arguments
        if ($LASTEXITCODE) { throw "dotnet failed $Arguments" }
    }
    $root = (New-Item -Type Directory "out/engine-$([guid]::NewGuid())").FullName
    $stage = "$root/net35"
    $fx = "$env:WINDIR/Microsoft.NET/Framework/v2.0.50727"
    $ref = "${env:ProgramFiles(x86)}/Reference Assemblies/Microsoft/Framework/v3.5"
    $tool = 'src/bin/Release/net10.0/ILBackport.dll'
    $cache = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$env:USERPROFILE/.nuget/packages" }
    $build = @('build','-c','Release','-p:NuGetAudit=false')
    if (!$Core) {
        Invoke-DesktopBuild ($build + @("$WindEngine/src/WindEngine",'-f','net10.0',
            '-p:CopyLocalLockFileAssemblies=true','--artifacts-path',"$root/engine"))
        $Core = "$root/engine/bin/WindEngine/release_net10.0/WindEngine.dll"
    }
    $deps = Split-Path $Core
    & ./build-json.ps1 -Output $stage
    $libs = Get-Content profiles/net35.json -Raw | ConvertFrom-Json -AsHashtable
    $libs.UnsignedCopy = $true
    $libs.CompatibleOnly = $libs.DropResources = $false
    $libs | ConvertTo-Json -Depth 8 | Set-Content "$stage/libraries.json"
    $zstd = "$cache/zstdsharp.port/0.8.8/lib/net462/ZstdSharp.dll"
    if ([Reflection.AssemblyName]::GetAssemblyName($zstd).FullName -ne [Reflection.AssemblyName]::GetAssemblyName("$deps/ZstdSharp.dll").FullName) {
        throw 'Expected matching ZstdSharp inputs for desktop and modern builds'
    }
    Invoke-DesktopBuild @($tool,$zstd,$stage,$fx,$ref,'profiles/zstdsharp.net35.json')
    foreach ($inputPath in "$deps/StbTrueTypeSharp.dll","$deps/StbImageSharp.dll","$deps/NLayer.dll") {
        "$inputPath $((Get-FileHash $inputPath).Hash)"
        Invoke-DesktopBuild @($tool,$inputPath,$stage,$fx,$ref,"$stage/libraries.json")
    }
    Invoke-DesktopBuild @($tool,"$cache/markdig/1.6.0/lib/net462/Markdig.dll",$stage,$fx,$ref,'profiles/markdig.net35.json')
    Invoke-DesktopBuild @($tool,$Core,$stage,$fx,$ref,'profiles/engine-desktop.net35.json')
    $report = Get-Content "$stage/WindEngine.dll.report.json" -Raw | ConvertFrom-Json -AsHashtable
    if ($report.Blocked.Count -ne 0) { throw "Blocked families in $stage" }
    $null = New-Item -Type Directory $dest
    Get-ChildItem $stage -File | Copy-Item -Destination $dest
    "Engine output $dest"
} finally { Pop-Location }
