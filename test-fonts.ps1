param([string]$WindEngine = "$PSScriptRoot\..\WindEngine", [string]$Output = "$PSScriptRoot\out\win35")
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    $Output = (Resolve-Path $Output).Path
    $fx = "$env:WINDIR\Microsoft.NET\Framework\v2.0.50727"
    $ref = "$([Environment]::GetFolderPath('ProgramFilesX86'))\Reference Assemblies\Microsoft\Framework\v3.5"
    $sdk = "$env:ProgramFiles\dotnet"
    $csc = "$sdk\sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
    $modern = (Get-ChildItem "$sdk\packs\Microsoft.NETCore.App.Ref\10.*\ref\net10.0" -Directory | Select-Object -Last 1).FullName
    $common = @($csc,'/nologo','/noconfig','/nostdlib','/optimize+','/langversion:12','tests\protocol\Fonts.cs')
    $reference = "$PSScriptRoot\out\font-reference"
    $null = New-Item -Type Directory -Force $reference
    Copy-Item "$WindEngine\src\WindEngine\bin\Release\net10.0\WindEngine.dll" $reference -Force
    $assets = Get-Content "$WindEngine\src\WindEngine\obj\project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
    $key = $assets.targets['net10.0'].Keys | Where-Object { $_ -like 'StbTrueTypeSharp/*' }
    $lib = $assets.targets['net10.0'][$key].runtime.Keys | Select-Object -First 1
    $stb = $assets.packageFolders.Keys | ForEach-Object { Join-Path $_ $assets.libraries[$key].path $lib } |
        Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    Copy-Item $stb $reference -Force
    $fixtures = "$WindEngine\tests\WindEngine.Tests\Fixtures\text"
    dotnet @common /unsafe+ /define:MODERN "/r:$reference\WindEngine.dll" "/r:$reference\StbTrueTypeSharp.dll" "/r:$modern\System.Runtime.dll" "/r:$modern\System.Console.dll" "/r:$modern\System.Numerics.Vectors.dll" "/out:$reference\Fonts.dll"
    if ($LASTEXITCODE) { throw 'Modern font probe compilation failed' }
    '{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}' | Set-Content "$reference\Fonts.runtimeconfig.json"
    dotnet @common /unsafe- "/r:$fx\mscorlib.dll" "/r:$fx\System.dll" "/r:$ref\System.Core.dll" "/r:$Output\WindEngine.dll" "/r:$Output\Legacy.dll" "/r:$Output\WindEngine.Fonts.Legacy.dll" "/out:$Output\Fonts.exe"
    if ($LASTEXITCODE) { throw 'Classic font probe compilation failed' }
    dotnet "$reference\Fonts.dll" $fixtures "$reference\fonts.bin"
    if ($LASTEXITCODE) { throw 'Modern font probe failed' }
    & "$Output\Fonts.exe" $fixtures "$Output\fonts.bin"
    if ($LASTEXITCODE) { throw 'Legacy font probe failed' }
    $hash = (Get-FileHash "$reference\fonts.bin").Hash
    if ((Get-FileHash "$Output\fonts.bin").Hash -ne $hash) { throw 'Glyph metrics, masks or rendered pixels differ' }
    Write-Host "PASS 5 TrueType fonts, 30 rendered surfaces, 6 atlas checks, SHA256 $hash"
} finally { Pop-Location }
