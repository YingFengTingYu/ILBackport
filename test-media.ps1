param([string]$WindEngine="$PSScriptRoot/../WindEngine", [string]$Core)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    function Invoke-MediaBuild([string[]]$Arguments) {
        dotnet @Arguments
        if ($LASTEXITCODE) { throw "dotnet failed $Arguments" }
    }
    $root = (New-Item -Type Directory "out/media-$([guid]::NewGuid())").FullName
    "Evidence $root"
    $modern = (New-Item -Type Directory "$root/modern").FullName
    $dest = (New-Item -Type Directory "$root/net35").FullName
    $fixtures = (Resolve-Path "$WindEngine/tests/WindEngine.Tests/Fixtures/audio").Path
    $cache = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$env:USERPROFILE/.nuget/packages" }
    if (!$Core) {
        Invoke-MediaBuild @('build',"$WindEngine/src/WindEngine",'-c','Release','-f','net10.0','--artifacts-path',"$root/engine")
        $Core = "$root/engine/bin/WindEngine/release_net10.0/WindEngine.dll"
    }
    Copy-Item $Core,"$cache/markdig/1.6.0/lib/net10.0/Markdig.dll","$cache/nlayer/3.0.0/lib/net8.0/NLayer.dll" $modern
    $fx = "$env:WINDIR/Microsoft.NET/Framework/v2.0.50727"
    $ref = "${env:ProgramFiles(x86)}/Reference Assemblies/Microsoft/Framework/v3.5"
    $tool = 'src/bin/Release/net10.0/ILBackport.dll'
    $csc = "$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
    $flags = @($csc,'/nologo','/nostdlib','/noconfig','/optimize+')
    $old = @("/r:$fx/mscorlib.dll","/r:$fx/System.dll","/r:$fx/System.Xml.dll","/r:$ref/System.Core.dll","/r:$ref/System.Xml.Linq.dll")
    $net10 = (Get-ChildItem "$env:ProgramFiles/dotnet/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0" -Directory | Select-Object -Last 1).FullName
    $refs = @(Get-ChildItem "$net10/*.dll" | ForEach-Object { "/r:$($_.FullName)" })
    Invoke-MediaBuild ($flags + $refs + @("/r:$modern/WindEngine.dll","/out:$modern/Media.exe",'tests/native/Media.cs'))
    '{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}' | Set-Content "$modern/Media.runtimeconfig.json"
    Invoke-MediaBuild @("$modern/Media.exe",$fixtures,"$root/modern.pcm",'10')
    Invoke-MediaBuild @('build','src','-c','Release')
    Invoke-MediaBuild ($flags + $old + @('/target:library','/unsafe+','/define:NATIVE_SPANS',"/out:$dest/Legacy.dll") + (Get-ChildItem runtime/*.cs).FullName)
    $profile = Get-Content profiles/net35.json -Raw | ConvertFrom-Json -AsHashtable
    $profile.UnsignedCopy = $true
    $profile.CompatibleOnly = $profile.DropResources = $false
    $profile | ConvertTo-Json -Depth 8 | Set-Content "$dest/nlayer.json"
    Invoke-MediaBuild @($tool,"$modern/NLayer.dll",$dest,$fx,$ref,"$dest/nlayer.json")
    Invoke-MediaBuild @($tool,"$cache/markdig/1.6.0/lib/net462/Markdig.dll",$dest,$fx,$ref,'profiles/markdig.net35.json')
    $profile = Get-Content profiles/resources.net35.json -Raw | ConvertFrom-Json -AsHashtable
    $profile.References = @('Markdig','NLayer')
    $profile.Include = @('WindEngine.UI.Controls.UiMarkdownDocument','WindEngine.Audio.Decoding.Mp3MusicDecoder','WindEngine.Audio.Decoding.VorbisMusicDecoder')
    $profile | ConvertTo-Json -Depth 8 | Set-Content "$dest/core.json"
    Invoke-MediaBuild @($tool,$Core,$dest,$fx,$ref,"$dest/core.json")
    $expected = [IO.File]::ReadAllBytes("$root/modern.pcm")
    foreach ($arch in 'x86','x64') {
        Invoke-MediaBuild ($flags + $old + @("/platform:$arch","/r:$dest/WindEngine.dll","/r:$dest/Legacy.dll","/out:$dest/$arch.exe",'tests/native/Media.cs'))
        & "$dest/$arch.exe" $fixtures "$root/$arch.pcm" 2
        if ($LASTEXITCODE) { throw "Media $arch" }
        if ((Get-FileHash "$root/$arch.pcm.txt").Hash -ne (Get-FileHash "$root/modern.pcm.txt").Hash) { throw "Markdown mismatch $arch" }
        $actual = [IO.File]::ReadAllBytes("$root/$arch.pcm")
        if ($actual.Length -ne $expected.Length) { throw "PCM length $arch" }
        $peak = 0.0
        for ($i=0; $i -lt $expected.Length; $i+=4) {
            $peak = [Math]::Max($peak, [Math]::Abs([double][BitConverter]::ToSingle($expected,$i)-[BitConverter]::ToSingle($actual,$i)))
        }
        if ($peak -gt 0.0001) { throw "PCM peak error $peak" }
        "PASS CLR 2 $arch Markdown, $($actual.Length/4) samples, peak difference $peak"
    }
} finally { Pop-Location }
