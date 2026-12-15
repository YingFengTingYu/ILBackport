param([string]$Feed="$PSScriptRoot/out/feed",[string]$PhoneRefs="$PSScriptRoot/out/sdk/refs")
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$version=([xml](Get-Content "$PSScriptRoot/build/ILBackport.Build.csproj" -Raw)).Project.PropertyGroup.Version
$root=(New-Item -Type Directory "$PSScriptRoot/out/phone-records-$([guid]::NewGuid())").FullName
"Evidence $root"
[IO.Compression.ZipFile]::ExtractToDirectory("$Feed/ILBackport.Build.$version.nupkg", "$root/package")
$tool="$root/package/tools/net10.0/ILBackport.dll"
$dest=(New-Item -Type Directory "$root/wp7").FullName
Copy-Item "$root/package/tools/wp7/Legacy.dll" $dest
Copy-Item "$root/package/tools/wp7/ILBackport.PhoneJson.dll" $dest
$csc="$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
$modern=(Get-ChildItem "$env:ProgramFiles/dotnet/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0" -Directory | Select-Object -Last 1).FullName
$refs=Get-ChildItem "$modern/*.dll"|ForEach-Object {"/r:$($_.FullName)"}
$flags=@($csc,'/nologo','/noconfig','/nostdlib','/optimize+','/unsafe-')
dotnet @flags @refs "/analyzer:$modern/../../analyzers/dotnet/cs/System.Text.Json.SourceGeneration.dll" "/out:$root/PhoneRecords.dll" "$PSScriptRoot/tests/native/PhoneRecords.cs"
if ($LASTEXITCODE) { throw 'fixture build' }
'{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}' | Set-Content "$root/PhoneRecords.runtimeconfig.json"
dotnet "$root/PhoneRecords.dll"
if ($LASTEXITCODE) { throw "baseline $LASTEXITCODE" }
$profile=@{
    Target='wp7'
    Types=@{'Microsoft.Win32.SafeHandles.SafeFileHandle'='ILBackport.PositionedReader'}
    InternalsVisibleTo=@('Reader.Host')
    LowerInlineIndexes=$true
    References=@('ILBackport.PhoneJson')
    CopyCasts=@('PhoneRecords::Bytes')
    WriteBackCasts=@('PhoneRecords::Pixels','PhoneRecords::Reorder')
}
$profile|ConvertTo-Json|Set-Content "$root/profile.json"
dotnet $tool "$root/PhoneRecords.dll" $dest $PhoneRefs $PhoneRefs "$root/profile.json"
if ($LASTEXITCODE) { throw 'phone conversion' }
dotnet $tool verify $dest $PhoneRefs Legacy PhoneRecords ILBackport.PhoneJson
if ($LASTEXITCODE) { throw 'phone verification' }
$copy=(New-Item -Type Directory "$root/rebound").FullName
Copy-Item "$dest/*.dll" $copy
& "$PSScriptRoot/rebind-phone.ps1" -Out $copy -Assemblies @('Legacy','PhoneRecords','ILBackport.PhoneJson') -Cecil "$root/package/tools/net10.0/Mono.Cecil.dll"
'class Runner { static int Main() => System.Environment.Version.Major == 2 ? PhoneRecords.Main() : 99; }'|Set-Content "$root/Runner.cs"
foreach ($arch in 'x86','x64') {
    dotnet @flags "/platform:$arch" "/r:$env:WINDIR/Microsoft.NET/Framework/v2.0.50727/mscorlib.dll" "/r:$copy/PhoneRecords.dll" "/out:$copy/run-$arch.exe" "$root/Runner.cs"
    if ($LASTEXITCODE) { throw "runner $arch" }
    & "$copy/run-$arch.exe"
    if ($LASTEXITCODE) { throw "rebound $arch result $LASTEXITCODE" }
    "PASS WP7 shared and paired arrays, packed views, stack buffers, file I/O, priority fallback, JSON metadata and nodes on CLR 2 $arch"
}
