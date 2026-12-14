param([string]$WindEngine,[string]$Output)
$ErrorActionPreference = 'Stop'
$WindEngine = (Resolve-Path $WindEngine).Path
$pack = "$WindEngine\tools\WindEngine.Pack"
dotnet build $pack -c Release -f net10.0 -p:NuGetAudit=false -v:q
if ($LASTEXITCODE) { throw 'WindPack build failed' }
$cli = "$pack\bin\Release\net10.0\WindEngine.Pack.dll"
$inputDir = Join-Path $Output 'source'
$assets = Join-Path $Output 'wind-assets'
$null = New-Item -ItemType Directory -Force $inputDir,$assets
$fixtures = "$WindEngine\tests\WindEngine.Tests\Fixtures\text"
Copy-Item "$PSScriptRoot\pack\*","$fixtures\Roboto-Variable.ttf","$fixtures\NotoSansArabic-Regular.ttf" $inputDir -Force
dotnet $cli bundle "$WindEngine\assets\engine.pack.json" "$assets\engine.catalog"
if ($LASTEXITCODE) { throw 'Engine catalog build failed' }
dotnet $cli bundle "$inputDir\editor.pack.json" "$assets\editor.catalog"
if ($LASTEXITCODE) { throw 'Editor catalog build failed' }
