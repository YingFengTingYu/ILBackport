param([string]$Feed="$PSScriptRoot/out/feed",[string]$PhoneRefs="$PSScriptRoot/out/sdk/refs")
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$version=([xml](Get-Content "$PSScriptRoot/build/ILBackport.Build.csproj" -Raw)).Project.PropertyGroup.Version
$root=(New-Item -Type Directory "$PSScriptRoot/out/phone-calls-$([guid]::NewGuid())").FullName
"Evidence $root"
[IO.Compression.ZipFile]::ExtractToDirectory("$Feed/ILBackport.Build.$version.nupkg", "$root/package")
$tool="$root/package/tools/net10.0/ILBackport.dll"
$dest=(New-Item -Type Directory "$root/wp7").FullName
Copy-Item "$root/package/tools/wp7/Legacy.dll" $dest
Copy-Item "$root/package/tools/wp7/ILBackport.WebSockets.dll" $dest
$csc="$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
$modern=(Get-ChildItem "$env:ProgramFiles/dotnet/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0" -Directory | Select-Object -Last 1).FullName
$refs=Get-ChildItem "$modern/*.dll"|ForEach-Object {"/r:$($_.FullName)"}
$flags=@($csc,'/nologo','/noconfig','/nostdlib','/optimize+','/unsafe-')
dotnet @flags @refs /define:TRACE "/out:$root/PhoneCalls.dll" "$PSScriptRoot/tests/native/PhoneCalls.cs"
if ($LASTEXITCODE) { throw 'fixture build' }
'{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}' | Set-Content "$root/PhoneCalls.runtimeconfig.json"
dotnet "$root/PhoneCalls.dll"
if ($LASTEXITCODE) { throw "baseline $LASTEXITCODE" }
$profile=@{Target='wp7';RedirectCalls=@{}}
foreach ($level in 'Warning','Error') {
    $profile.RedirectCalls["System.Void System.Diagnostics.Trace::Trace$level(System.String)"]="System.Void ILBackport.PhoneDiagnostics::Trace$level(System.String)"
}
$profile|ConvertTo-Json|Set-Content "$root/profile.json"
dotnet $tool "$root/PhoneCalls.dll" $dest $PhoneRefs $PhoneRefs "$root/profile.json"
if ($LASTEXITCODE) { throw 'phone conversion' }
dotnet $tool verify $dest $PhoneRefs Legacy PhoneCalls ILBackport.WebSockets
if ($LASTEXITCODE) { throw 'phone verification' }
$copy=(New-Item -Type Directory "$root/rebound").FullName
Copy-Item "$dest/*.dll" $copy
& "$PSScriptRoot/rebind-phone.ps1" -Out $copy -Assemblies @('Legacy','PhoneCalls','ILBackport.WebSockets') -Cecil "$root/package/tools/net10.0/Mono.Cecil.dll"
$runtime=[Mono.Cecil.ModuleDefinition]::ReadModule("$copy/Legacy.dll")
try {
    foreach ($name in 'TraceError','TraceWarning') {
        $method=$runtime.GetType('ILBackport.PhoneDiagnostics').Methods | Where-Object Name -eq $name
        if (!($method.Body.Instructions | Where-Object { $_.OpCode.Name -eq 'call' -and $_.Operand.FullName -eq 'System.Void System.Diagnostics.Debug::WriteLine(System.String)' })) { throw "Missing log output $name" }
    }
} finally { $runtime.Dispose() }
'class Runner { static int Main() => System.Environment.Version.Major == 2 ? PhoneCalls.Main() : 99; }'|Set-Content "$root/Runner.cs"
foreach ($arch in 'x86','x64') {
    dotnet @flags "/platform:$arch" "/r:$env:WINDIR/Microsoft.NET/Framework/v2.0.50727/mscorlib.dll" "/r:$copy/PhoneCalls.dll" "/out:$copy/run-$arch.exe" "$root/Runner.cs"
    if ($LASTEXITCODE) { throw "runner $arch" }
    & "$copy/run-$arch.exe"
    if ($LASTEXITCODE) { throw "rebound $arch result $LASTEXITCODE" }
    "PASS WP7 phone calls rebound on CLR 2 $arch"
    $fx="$env:WINDIR/Microsoft.NET/Framework/v2.0.50727"
    $ref="${env:ProgramFiles(x86)}/Reference Assemblies/Microsoft/Framework/v3.5"
    dotnet @flags "/platform:$arch" "/r:$fx/mscorlib.dll" "/r:$fx/System.dll" "/r:$ref/System.Core.dll" `
        "/r:$copy/Legacy.dll" "/r:$copy/ILBackport.WebSockets.dll" "/out:$copy/socket-$arch.exe" "$PSScriptRoot/tests/native/SocketChecks.cs"
    if ($LASTEXITCODE) { throw "socket build $arch" }
    & "$copy/socket-$arch.exe"
    if ($LASTEXITCODE) { throw "rebound socket $arch result $LASTEXITCODE" }
}
