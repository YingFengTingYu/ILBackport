param([string]$Feed="$PSScriptRoot/out/feed")
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$version = ([xml](Get-Content "$PSScriptRoot/build/ILBackport.Build.csproj" -Raw)).Project.PropertyGroup.Version
$root = (New-Item -ItemType Directory "$PSScriptRoot/out/inline-borrows-$([guid]::NewGuid())").FullName
[IO.Compression.ZipFile]::ExtractToDirectory("$Feed/ILBackport.Build.$version.nupkg", "$root/package")
$tool = "$root/package/tools/net10.0/ILBackport.dll"
$dest = (New-Item -ItemType Directory "$root/net35").FullName
Copy-Item "$root/package/tools/net35/Legacy.dll" $dest
$fx = "$env:WINDIR/Microsoft.NET/Framework/v2.0.50727"
$ref = "${env:ProgramFiles(x86)}/Reference Assemblies/Microsoft/Framework/v3.5"
$modern = (Get-ChildItem "$env:ProgramFiles/dotnet/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0" -Directory | Select-Object -Last 1).FullName
$csc = "$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
$flags = @($csc,'/nologo','/noconfig','/nostdlib','/optimize+')
$source = @("/r:$modern/System.Runtime.dll","/r:$modern/System.Console.dll","/r:$modern/System.Memory.dll","$PSScriptRoot/tests/native/InlineBorrows.cs")
dotnet @flags @source /define:ACCEPT "/out:$root/Probe.exe"
if ($LASTEXITCODE) { throw 'compile' }
'{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}' | Set-Content "$root/Probe.runtimeconfig.json"
dotnet "$root/Probe.exe" 10
if ($LASTEXITCODE) { throw 'modern' }
$infer = @{Target='net35';InferNativeInlineBorrows=$true}
($infer + @{LowerSpanReturns=$true}) | ConvertTo-Json | Set-Content "$root/profile.json"
dotnet $tool "$root/Probe.exe" $dest $fx $ref "$root/profile.json"
if ($LASTEXITCODE) { throw 'conversion' }
$report = Get-Content "$dest/Probe.exe.report.json" -Raw | ConvertFrom-Json -AsHashtable
$b = $report.InlineBorrows
if ($report.OmittedMembers.Count -or $report.SpanReturns.Count -ne 2 -or $b.Sites.Count -ne 2 -or
    $b.StackSites -ne 3 -or $b.PinnedSites -ne 2 -or
    $b.PinLocals -ne 1 -or $b.ReturnedAliases.Count -ne 3 -or $b.CheckedParameters.Count -ne 6) {
    throw "Unexpected proof $($b | ConvertTo-Json -Depth 5)"
}
'class Runner { static int Main() => Probe.Main(new string[] { "2" }); }' | Set-Content "$root/Runner.cs"
foreach ($arch in 'x86','x64') {
    dotnet @flags "/r:$fx/mscorlib.dll" "/r:$dest/Probe.exe" "/platform:$arch" "/out:$dest/run-$arch.exe" "$root/Runner.cs"
    if ($LASTEXITCODE) { throw "host $arch" }
    & "$dest/run-$arch.exe"
    if ($LASTEXITCODE) { throw "execution $arch" }
}

function Assert-Rejection($name, $profile, $reason) {
    $profile | ConvertTo-Json | Set-Content "$root/profile.json"
    dotnet $tool "$root/$name.dll" $dest $fx $ref "$root/profile.json" *> "$root/$name.log"
    if (!$LASTEXITCODE -or (Test-Path "$dest/$name.dll") -or !(Select-String -Path "$root/$name.log" -SimpleMatch $reason)) {
        Get-Content "$root/$name.log" -First 5
        throw "Expected $reason for $name"
    }
}
$cases = @{
    RETURN='returned alias'
    LOOP='indirect or redirected call'
    POINTER='unknown consumer'
    FIELD='stored alias'
    RESET='indirect or redirected call'
    BRANCH='indirect or redirected call'
    HANDLER='unsupported control flow'
}
foreach ($case in $cases.Keys) {
    dotnet @flags @source /unsafe+ /target:library "/define:$case" "/out:$root/$case.dll"
    if ($LASTEXITCODE) { throw "compile $case" }
    Assert-Rejection $case $infer "Unproven inline borrow: $($cases[$case])"
}
$explicit = @{Target='net35';NativeInlineBorrows=@('System.Void Probe::Bad(Probe/Sink,System.Boolean)')}
dotnet @flags @source /target:library /define:UNSTABLE "/out:$root/UNSTABLE.dll"
if ($LASTEXITCODE) { throw 'compile UNSTABLE' }
Assert-Rejection UNSTABLE $infer 'Unstable reference'
Assert-Rejection POINTER $explicit 'Unproven inline borrow: unknown consumer'
Assert-Rejection LOOP ($explicit + @{InferNativeInlineBorrows=$true}) 'Choose inferred or explicit'
Assert-Rejection LOOP ($infer + @{AllowUnsafe=$false}) 'require unsafe net35'
Assert-Rejection LOOP @{Target='wp7';InferNativeInlineBorrows=$true} 'require unsafe net35'
"PASS inline borrows, $($cases.Count) escape/control flow negatives, unstable pin, explicit checks and target gates. Evidence $root"
