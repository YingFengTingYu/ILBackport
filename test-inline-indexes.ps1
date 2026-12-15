param([string]$Feed="$PSScriptRoot/out/feed",[string]$PhoneRefs="$PSScriptRoot/out/sdk/refs")
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$version = ([xml](Get-Content "$PSScriptRoot/build/ILBackport.Build.csproj" -Raw)).Project.PropertyGroup.Version
$root = (New-Item -Type Directory "$PSScriptRoot/out/inline-indexes-$([guid]::NewGuid())").FullName
"Evidence $root"
[IO.Compression.ZipFile]::ExtractToDirectory("$Feed/ILBackport.Build.$version.nupkg", "$root/package")
$tool = "$root/package/tools/net10.0/ILBackport.dll"
$fx = "$env:WINDIR/Microsoft.NET/Framework/v2.0.50727"
$ref = "${env:ProgramFiles(x86)}/Reference Assemblies/Microsoft/Framework/v3.5"
$modern = (Get-ChildItem "$env:ProgramFiles/dotnet/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0" -Directory | Select-Object -Last 1).FullName
$csc = "$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
$flags = @($csc,'/nologo','/noconfig','/nostdlib','/optimize+','/unsafe-')
$fixture = "$PSScriptRoot/tests/native/IndexedViews.cs"
$source = @("/r:$modern/System.Runtime.dll","/r:$modern/System.Memory.dll",$fixture)
foreach ($case in 'Producer','Conflict','Open','Client','Leak','Indirect','Modern') {
    $symbols = if ($case -eq 'Conflict') { 'PRODUCER,CONFLICT' } else { $case.ToUpperInvariant() }
    $kind = if ($case -eq 'Modern') { 'exe' } else { 'library' }
    $extra = @()
    if ($case -notin 'Producer','Conflict','Open') { $extra = @("/r:$root/Producer.dll") }
    dotnet @flags @source @extra "/define:$symbols" "/target:$kind" "/out:$root/$case.dll"
    if ($LASTEXITCODE) { throw "compile $case" }
}
'{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}' | Set-Content "$root/Modern.runtimeconfig.json"
dotnet "$root/Modern.dll"
if ($LASTEXITCODE) { throw 'modern' }
'class Runner { static int Main() => System.Environment.Version.Major == 2 && Direct.Check() == 0 ? Client.Check() : 8; }' | Set-Content "$root/Runner.cs"
foreach ($mode in 'net35-safe','wp7') {
    $dest=(New-Item -Type Directory "$root/$mode").FullName
    Copy-Item "$root/package/tools/$mode/Legacy.dll" $dest
    $phone = $mode -eq 'wp7'
    $target = if ($phone) { 'wp7' } else { 'net35' }
    $clr = if ($phone) { $PhoneRefs } else { $fx }
    $libs = if ($phone) { $PhoneRefs } else { $ref }
    $profile = @{ Target=$target; AllowUnsafe=$false; LowerInlineIndexes=$true }
    foreach ($case in 'Producer','Client','Leak','Indirect','Conflict','Open') {
        $profile.LowerInlineIndexes=$case -in 'Producer','Conflict'
        $profile.References=@()
        if ($case -in 'Client','Leak','Indirect') { $profile.References=@('Producer') }
        if ($case -eq 'Open') { $profile.CopyCasts=@('Projection::Convert') }
        $profile|ConvertTo-Json |Set-Content "$dest/profile.json"
        dotnet $tool "$root/$case.dll" $dest $clr $libs "$dest/profile.json" *> "$dest/$case.log"
        $rc=$LASTEXITCODE
        if ($case -eq 'Conflict') {
            if (!$rc -or (Test-Path "$dest/$case.dll") -or !(Select-String -Path "$dest/$case.log" -SimpleMatch 'Ambiguous indexed view')) {throw 'conflicting getter'}
            continue
        }
        $report = Get-Content "$dest/$case.dll.report.json" -Raw|ConvertFrom-Json -AsHashtable
        if ($case -in 'Leak','Indirect','Open') {
            $reason = if ($case -eq 'Open') { 'MemoryMarshal::AsBytes<T>' } else { 'Unsupported exported inline view' }
            if ($rc -ne 1 -or (Test-Path "$dest/$case.dll") -or !(($report.Blocked.Values|ConvertTo-Json) -like "*$reason*")) {
                throw "Unexpected rejection for $case"
            }
            continue
        }
        if ($rc -or $report.AllowUnsafe -or $report.OmittedMembers.Count -or
            ($case -eq 'Producer' -and $report.SpanReturns.Count -ne 2)) { throw "conversion $case" }
    }
    $direct = @("/r:$clr/mscorlib.dll","/r:$dest/Producer.dll","/r:$dest/Legacy.dll",$fixture,'/target:library')
    dotnet @flags @direct /define:DIRECT "/out:$dest/Direct.dll"
    if ($LASTEXITCODE) { throw "direct consumer $mode" }
    dotnet @flags @direct /define:DIRECT,INVALID "/out:$dest/Invalid.dll" *> "$dest/invalid.log"
    if (!$LASTEXITCODE -or !(Select-String -Path "$dest/invalid.log" -SimpleMatch 'CS1501')) { throw 'readonly write' }
    if ($phone) {
        dotnet $tool verify $dest $PhoneRefs Legacy Producer Client Direct
        if ($LASTEXITCODE) { throw 'WP7 assembly verification' }
        continue
    }
    $pe = "${env:ProgramFiles(x86)}/Microsoft SDKs/Windows/v10.0A/bin/NETFX 4.8 Tools/PEVerify.exe"
    if (Test-Path $pe) {
        foreach ($name in 'Producer','Client','Direct') {
            & $pe "$dest/$name.dll" /NOLOGO
            if ($LASTEXITCODE) { throw "PEVerify $name" }
        }
    } else { 'SKIP PEVerify (NETFX 4.8 Tools unavailable)' }
    foreach ($arch in 'x86','x64') {
        dotnet @flags "/platform:$arch" "/r:$fx/mscorlib.dll" "/r:$dest/Client.dll" "/r:$dest/Direct.dll" "/out:$dest/run-$arch.exe" "$root/Runner.cs"
        if ($LASTEXITCODE) { throw "compile $arch" }
        & "$dest/run-$arch.exe"
        if ($LASTEXITCODE) { throw "$mode $arch check $LASTEXITCODE" }
        "PASS CLR 2 $arch direct and converted managed inline views"
    }
}
'PASS managed inline indexes, GC, copy, slice bounds, readonly, escapes and open generic diagnostics'
