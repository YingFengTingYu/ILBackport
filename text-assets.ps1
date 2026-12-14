param([string]$WindEngine, [string]$Output, [string]$Profile)
$ErrorActionPreference = 'Stop'
# Flipside and standalone font probes have no mounted resource catalog.
# Keep the embedded table redirect local to those outputs.
$config = Get-Content $Profile -Raw | ConvertFrom-Json -AsHashtable
$config.RedirectCalls['T WindEngine.Text.Unicode.EngineTextResources::ReadStandalone(System.String,System.Func`2<System.ReadOnlyMemory`1<System.Byte>,T>)'] = 'T ILBackport.Library::ReadEmbedded(System.String,System.Func`2<System.ReadOnlyMemory`1<System.Byte>,T>)'
$config | ConvertTo-Json -Depth 10 | Set-Content "$Output/wind-embedded.json"
# Match EngineTextResources.ReadStandalone's logical names. The generic
# convert.ps1 path does not require or embed WindEngine's data.
Copy-Item "$WindEngine\licenses\components\Unicode\LICENSE.txt" "$Output\LICENSE.Unicode.txt" -Force
Copy-Item "$WindEngine\licenses\components\Unicode\ICU-LICENSE.txt" "$Output\LICENSE.ICU.txt" -Force
Copy-Item "$WindEngine\licenses\components\OpenTypeLanguageData\COPYING.txt" "$Output\LICENSE.OpenTypeLanguages.txt" -Force
foreach ($asset in ([ordered]@{
    OpenTypeLanguages = 'OpenTypeLanguages.txt'
    Unicode18 = 'Unicode18.bin'
    ThaiDictionary = 'thaidict.txt'
    BurmeseDictionary = 'burmesedict.txt'
}).GetEnumerator()) {
    $file = Join-Path $WindEngine 'assets\text' $asset.Value
    "/resource:$file,ILBackport.Resources.$($asset.Key)"
}
