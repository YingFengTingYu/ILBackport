param([string]$WindEngine = "$PSScriptRoot\..\WindEngine", [string]$Flipside = "$PSScriptRoot\..\Flipside", [string]$Output = "$PSScriptRoot\out\win35")
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    $fx = "$env:WINDIR\Microsoft.NET\Framework\v2.0.50727"
    $ref = "$([Environment]::GetFolderPath('ProgramFilesX86'))\Reference Assemblies\Microsoft\Framework\v3.5"
    $sdk = "$env:ProgramFiles\dotnet"
    $csc = "$sdk\sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
    $modern = (Get-ChildItem "$sdk\packs\Microsoft.NETCore.App.Ref\10.*\ref\net10.0" -Directory | Select-Object -Last 1).FullName
    $common = @($csc,'/nologo','/noconfig','/nostdlib','/unsafe-','/optimize+','/langversion:12','tests\protocol\Engine.cs')
    $reference = "$PSScriptRoot\out\engine"
    $null = New-Item -ItemType Directory -Force $reference
    Copy-Item "$WindEngine\src\WindEngine\bin\Release\net10.0\WindEngine.dll" $reference -Force
    $replay = "$PSScriptRoot\tests\bin\Release\net10.0"
    if (!(Test-Path "$replay\wind-assets\engine.catalog")) { throw 'Build the modern replay with build.ps1 first.' }
    Copy-Item "$replay\wind-assets" $reference -Recurse -Force
    Copy-Item "$replay\ZstdSharp.dll" $reference -Force
    $audio = "$WindEngine\tests\WindEngine.Tests\Fixtures\audio\mp3-mono-tone.mp3"
    $assets = Get-Content "$WindEngine\src\WindEngine\obj\project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
    $images = "$Flipside\assets\images"
    foreach ($package in 'NLayer','StbImageSharp') {
        $key = $assets.targets['net10.0'].Keys | Where-Object { $_ -like "$package/*" }
        $lib = $assets.targets['net10.0'][$key].runtime.Keys | Select-Object -First 1
        $source = $assets.packageFolders.Keys | ForEach-Object { Join-Path $_ $assets.libraries[$key].path $lib } |
            Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        Copy-Item $source $reference -Force
    }
    dotnet @common "/r:$reference\WindEngine.dll" "/r:$modern\System.Runtime.dll" "/r:$modern\System.Console.dll" "/r:$modern\System.Security.Cryptography.dll" "/r:$modern\System.Numerics.Vectors.dll" "/out:$reference\Engine.dll"
    if ($LASTEXITCODE) { throw 'Modern engine probe compilation failed' }
    '{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}' | Set-Content "$reference\Engine.runtimeconfig.json"
    dotnet @common "/r:$fx\mscorlib.dll" "/r:$fx\System.dll" "/r:$ref\System.Core.dll" "/r:$Output\WindEngine.dll" "/r:$Output\Legacy.dll" "/out:$Output\Engine.exe"
    if ($LASTEXITCODE) { throw 'Classic engine probe compilation failed' }
    $expected = dotnet "$reference\Engine.dll" $audio $images
    if ($LASTEXITCODE) { throw 'Modern engine probe failed' }
    $actual = & "$Output\Engine.exe" $audio $images
    if ($LASTEXITCODE -or !$actual -or $actual -ne $expected) { throw "Engine mismatch $actual vs $expected" }
    Write-Host "PASS $actual"
} finally { Pop-Location }
