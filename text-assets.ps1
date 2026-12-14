param([string]$WindEngine, [string]$Output)
$ErrorActionPreference = 'Stop'
# Match EngineTextResources.ReadStandalone's logical names. The generic
# convert.ps1 path does not require or embed WindEngine's data.
Copy-Item "$WindEngine\licenses\components\Unicode\LICENSE.txt" "$Output\LICENSE.Unicode.txt" -Force
Copy-Item "$WindEngine\licenses\components\Unicode\ICU-LICENSE.txt" "$Output\LICENSE.ICU.txt" -Force
foreach ($asset in ([ordered]@{
    Unicode18 = 'Unicode18.bin'
    ThaiDictionary = 'thaidict.txt'
    BurmeseDictionary = 'burmesedict.txt'
}).GetEnumerator()) {
    $file = Join-Path $WindEngine 'assets\text' $asset.Value
    "/resource:$file,ILBackport.Resources.$($asset.Key)"
}
