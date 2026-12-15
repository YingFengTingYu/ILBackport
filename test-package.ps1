param([switch]$SkipPack, [string]$Feed="$PSScriptRoot\out\feed")
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    if (!$SkipPack) { & .\pack-build.ps1 -Feed $Feed }
    $version = ([xml](Get-Content -Raw build/ILBackport.Build.csproj)).Project.PropertyGroup.Version
    $feed = (Resolve-Path $Feed).Path
    $package = "$feed\ILBackport.Build.$version.nupkg"
    $zip = [IO.Compression.ZipFile]::OpenRead($package)
    try {
        $allowed = @(
            '_rels/.rels', '[Content_Types].xml', 'package/services/metadata/core-properties/nuget.psmdcp',
            'ILBackport.Build.nuspec', 'LICENSE', 'LICENSE.Mono.Cecil.txt', 'README.md',
            'tools/wp7/Legacy.dll','tools/wp7/ILBackport.Zstd.dll','tools/wp7/ILBackport.Png.dll',
            'tools/wp7/StbImageSharp.dll','tools/wp7/StbTrueTypeSharp.dll','tools/wp7/ICSharpCode.SharpZipLib.dll',
            'tools/wp7/THIRD-PARTY.wp7.txt','tools/wp7/LICENSE.SharpZipLib.txt',
            'build/ILBackport.Build.targets', 'tools/profiles/default.json', 'tools/net35/Legacy.dll', 'tools/net35/ILBackport.Zstd.dll', 'tools/net35-safe/Legacy.dll',
            'tools/profiles/markdig.net35.json','tools/profiles/markdig.wp7.json','tools/profiles/json-net35/enc.json','tools/profiles/json-net35/memory.json',
            'tools/profiles/zstdsharp.net35.json',
            'tools/net35/ILBackport.WebSockets.dll','tools/wp7/ILBackport.WebSockets.dll',
            'tools/wp7/ILBackport.PhoneJson.dll','tools/profiles/nlayer.wp7.json',
            'tools/profiles/json-net35/pipe.json','tools/profiles/json-net35/serializer.json',
            'tools/net10.0/ILBackport.dll', 'tools/net10.0/ILBackport.runtimeconfig.json',
            'tools/net10.0/ILBackport.deps.json', 'tools/net10.0/Mono.Cecil.dll'
        )
        $diff = Compare-Object $allowed $zip.Entries.FullName -CaseSensitive
        if ($diff) { throw "Unexpected package contents: $diff" }
        function Get-PackageText([string]$file) {
            $reader = [IO.StreamReader]::new($zip.GetEntry($file).Open())
            try { return $reader.ReadToEnd() } finally { $reader.Dispose() }
        }
        $deps = Get-PackageText 'tools/net10.0/ILBackport.deps.json' | ConvertFrom-Json -AsHashtable
        $runtime = $deps.targets[$deps.runtimeTarget.name]
        if (!$runtime.Contains("ILBackport/$version")) { throw 'Converter version mismatch' }
        foreach ($library in $runtime.Values) {
            foreach ($file in $library.runtime.Keys) {
                if (!$zip.GetEntry("tools/net10.0/$([IO.Path]::GetFileName($file))")) {
                    throw "Missing build-time assembly $file"
                }
            }
        }
        if ((Get-PackageText 'tools/net10.0/ILBackport.dll').Contains($PSScriptRoot)) {
            throw 'Converter contains the local repository path'
        }
        $meta = ([xml](Get-PackageText 'ILBackport.Build.nuspec')).package.metadata
        if ($meta.id -cne 'ILBackport.Build' -or $meta.version -ne $version -or
            $meta.license.'#text' -ne 'MIT' -or $meta.license.type -ne 'expression' -or
            $meta.authors -ne 'YingFengTingYu' -or $meta.readme -ne 'README.md') { throw 'Package metadata mismatch' }
        $readme = Get-PackageText $meta.readme
        if (!$readme.Contains("Version=`"$version`"") -or
            $readme -match 'Flipside|WindEngine' -or
            !(Get-PackageText 'LICENSE.Mono.Cecil.txt').Contains('Jb Evain') -or
            !(Get-PackageText 'LICENSE').Contains('YingFengTingYu')) { throw 'Package documentation mismatch' }
        Write-Host "PASS package contents, MIT and third-party notices, $version"
    } finally { $zip.Dispose() }

    # Compile the first snippets straight from the packaged README in an empty consumer project.
    $work = (New-Item -ItemType Directory -Path "out\package test $([guid]::NewGuid().ToString('N'))").FullName
    Write-Host "Evidence $work"
    Set-Location $work
    $xml = [regex]::Match($readme, '(?s)```xml\s+(.*?)```').Groups[1].Value
    $code = [regex]::Match($readme, '(?s)```csharp\s+(.*?)```').Groups[1].Value
    if (!$xml -or !$code) { throw 'Missing quick start' }
    dotnet new classlib -n Scores -f net10.0 --no-restore
    if ($LASTEXITCODE) { throw 'Template failed' }
    $project = 'Scores\Scores.csproj'
    (Get-Content -Raw $project).Replace('</Project>', "$xml</Project>") | Set-Content $project
    Set-Content Scores\Class1.cs $code
    dotnet restore Scores --source $feed --packages "$work\packages" -p:NuGetAudit=false
    if ($LASTEXITCODE) { throw 'Restore failed' }
    dotnet build Scores -c Release --no-restore
    if ($LASTEXITCODE) { throw 'Readme build failed' }
    $legacy = "$work\Scores\bin\Release\ilbackport\net10.0\net35\Scores"
    if (!(Test-Path Scores\bin\Release\net10.0\Scores.dll) -or
        !(Test-Path "$legacy\Scores.dll.report.json") -or !(Test-Path "$legacy\build.json") -or
        (Get-ChildItem "$legacy\*.dll").Count -ne 2) { throw 'Unexpected consumer outputs' }
    $modern = (Get-FileHash 'Scores/bin/Release/net10.0/Scores.dll').Hash
    $tools = "$work/packages/ilbackport.build/$version/tools"
    foreach ($enabled in $true,$false,$true) {
        dotnet build Scores -c Release --no-restore "-p:ILBackportAllowUnsafe=$enabled"
        if ($LASTEXITCODE) { throw 'Policy switch failed' }
        $variant = if ($enabled) { 'net35' } else { 'net35-safe' }
        if ((Get-FileHash "$tools/$variant/Legacy.dll").Hash -ne (Get-FileHash "$legacy/Legacy.dll").Hash -or
            (Get-Content "$legacy/Scores.dll.report.json" -Raw | ConvertFrom-Json).AllowUnsafe -ne $enabled -or
            (Get-FileHash 'Scores/bin/Release/net10.0/Scores.dll').Hash -ne $modern) { throw "Stale $variant output" }
    }
    Write-Host 'PASS MSBuild native -> safe -> native without replacing modern output'
    Set-Location $legacy
    $fx = "$env:WINDIR\Microsoft.NET\Framework\v2.0.50727"
    $csc = "$env:ProgramFiles\dotnet\sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
    @"
using System;
class Test {
    static int Main() {
        Console.WriteLine("CLR {0}, Score.Limit(123) = {1}", Environment.Version, Score.Limit(123));
        return Environment.Version.Major == 2 && Score.Limit(123) == 100 && Score.Limit(-1) == 0 && Score.Limit(75) == 75 ? 0 : 1;
    }
}
"@ | Set-Content Test.cs
    dotnet $csc /nologo /noconfig /nostdlib "/r:$fx\mscorlib.dll" /r:Legacy.dll /r:Scores.dll Test.cs
    if ($LASTEXITCODE) { throw 'CLR 2 consumer compile failed' }
    & .\Test.exe
    if ($LASTEXITCODE) { throw 'CLR 2 consumer failed' }
    Write-Host "PASS README on CLR 2, SHA256 $((Get-FileHash $package).Hash)"
} finally { Pop-Location }
