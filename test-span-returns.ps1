param([string]$Feed="$PSScriptRoot/out/feed")
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$version = ([xml](Get-Content "$PSScriptRoot/build/ILBackport.Build.csproj" -Raw)).Project.PropertyGroup.Version
$root = (New-Item -ItemType Directory "$PSScriptRoot/out/span-returns-$([guid]::NewGuid())").FullName
[IO.Compression.ZipFile]::ExtractToDirectory("$Feed/ILBackport.Build.$version.nupkg", "$root/package")
$tool = "$root/package/tools/net10.0/ILBackport.dll"
$dest = (New-Item -ItemType Directory "$root/net35").FullName
Copy-Item "$root/package/tools/net35/Legacy.dll" $dest
$fx = "$env:WINDIR/Microsoft.NET/Framework/v2.0.50727"
$ref = "${env:ProgramFiles(x86)}/Reference Assemblies/Microsoft/Framework/v3.5"
$modern = (Get-ChildItem "$env:ProgramFiles/dotnet/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0" -Directory | Select-Object -Last 1).FullName
$csc = "$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
$flags = @($csc,'/nologo','/noconfig','/nostdlib','/optimize+','/unsafe-')
$fixture = "$PSScriptRoot/tests/native/SplitViews.cs"
$source = @("/r:$modern/System.Runtime.dll","/r:$modern/System.Console.dll","/r:$modern/System.Memory.dll",$fixture)
foreach ($name in 'Producer','Bridge','Check') {
    $ext = if ($name -eq 'Check') { 'exe' } else { 'dll' }
    $kind = if ($name -eq 'Check') { 'exe' } else { 'library' }
    dotnet @flags @source "/define:$($name.ToUpperInvariant())" "/target:$kind" "/out:$root/$name.$ext"
    if ($LASTEXITCODE) { throw "compile $name" }
    $source += "/r:$root/$name.$ext"
}
'{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}' | Set-Content "$root/Check.runtimeconfig.json"
dotnet "$root/Check.exe" 10
if ($LASTEXITCODE) { throw 'modern' }
$profile = @{Target='net35';References=@();LowerSpanReturns=$true}
foreach ($name in 'Producer','Bridge','Check') {
    $ext = if ($name -eq 'Check') { 'exe' } else { 'dll' }
    $profile.LowerSpanReturns = $name -ne 'Check'
    $profile | ConvertTo-Json | Set-Content "$root/view.json"
    dotnet $tool "$root/$name.$ext" $dest $fx $ref "$root/view.json"
    if ($LASTEXITCODE) { throw "conversion $name" }
    $report = Get-Content "$dest/$name.$ext.report.json" -Raw | ConvertFrom-Json -AsHashtable
    if ($report.OmittedMembers.Count -or ($profile.LowerSpanReturns -and $report.SpanReturns.Count -ne 2)) {
        throw "missing returns $name"
    }
    $profile.References += $name
}
dotnet @flags @source /define:RAW /unsafe+ /target:library "/out:$root/Raw.dll"
if ($LASTEXITCODE) { throw 'pointer fixture' }
dotnet $tool "$root/Raw.dll" $dest $fx $ref "$root/view.json" *> "$root/pointer.log"
if (!$LASTEXITCODE -or (Test-Path "$dest/Raw.dll") -or !(Select-String -Path "$root/pointer.log" -SimpleMatch 'Unsupported exported inline view')) {
    throw 'Unexpected pointer escape'
}
$direct = @("/r:$fx/mscorlib.dll","/r:$dest/Producer.dll","/r:$dest/Bridge.dll","/r:$dest/Legacy.dll",$fixture)
dotnet @flags @direct /define:DIRECT,INVALID "/out:$dest/Invalid.exe" *> "$root/readonly.log"
if (!$LASTEXITCODE -or !(Select-String -Path "$root/readonly.log" -SimpleMatch 'CS8331')) { throw 'readonly ref is writable' }
'class Runner { static int Main() => Check.Main(new string[] { "2" }); }' | Set-Content "$root/Runner.cs"
foreach ($arch in 'x86','x64') {
    dotnet @flags @direct /define:DIRECT "/platform:$arch" "/out:$dest/direct-$arch.exe"
    if ($LASTEXITCODE) { throw "direct compile $arch" }
    & "$dest/direct-$arch.exe"
    if ($LASTEXITCODE) { throw "direct execution $arch" }
    dotnet @flags "/r:$fx/mscorlib.dll" "/r:$dest/Check.exe" "/platform:$arch" "/out:$dest/test-$arch.exe" "$root/Runner.cs"
    if ($LASTEXITCODE) { throw "consumer host $arch" }
    & "$dest/test-$arch.exe"
    if ($LASTEXITCODE) { throw "consumer execution $arch" }
}
"PASS direct CLR 2 and converted clients, readonly enforcement and raw escape rejection. Evidence $root"
