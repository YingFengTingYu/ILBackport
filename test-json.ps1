param([string]$Assets="$PSScriptRoot/../Flipside/assets")
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    $root = (New-Item -ItemType Directory "out/json-test-$([guid]::NewGuid())").FullName
    "Evidence $root"
    $dest = "$root/net35"
    & ./build-json.ps1 -Output $dest
    foreach ($name in 'System.Text.Json','System.IO.Pipelines') {
        $report = Get-Content "$dest/$name.dll.report.json" -Raw | ConvertFrom-Json -AsHashtable
        if ($report.Blocked.Count -or $report.OmittedMembers.Count -or $report.MethodRoots.Count -or $report.PublicApiRoots) {
            throw "Expected an unsliced $name"
        }
    }
    $report = Get-Content "$dest/System.Memory.dll.report.json" -Raw | ConvertFrom-Json -AsHashtable
    if (!$report.PublicApiRoots -or $report.Blocked.Count -or $report.MethodRoots.Count -or $report.RejectBodies.Count) {
        throw 'Expected the public API of System.Memory outside shared runtime types'
    }
    Add-Type -Path ./src/bin/Release/net10.0/Mono.Cecil.dll
    $cache = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$env:USERPROFILE/.nuget/packages" }
    $original = [Mono.Cecil.ModuleDefinition]::ReadModule("$cache/system.memory/4.6.3/lib/net462/System.Memory.dll")
    $port = [Mono.Cecil.ModuleDefinition]::ReadModule("$dest/System.Memory.dll")
    $legacy = [Mono.Cecil.ModuleDefinition]::ReadModule("$dest/Legacy.dll")
    function Test-ExportedType($t) {
        if ($t.IsPublic) { return $true }
        if (!$t.IsNestedPublic -and !$t.IsNestedFamily -and !$t.IsNestedFamilyOrAssembly) { return $false }
        return Test-ExportedType $t.DeclaringType
    }
    try {
        $count = $shared = 0
        foreach ($t in $original.GetTypes()) {
            if (!(Test-ExportedType $t)) { continue }
            $outType = $port.GetType($t.FullName)
            if ($t.FullName.Split('/')[0] -in $report.ExternalTypes) {
                if ($outType) { throw "Duplicate memory type $t" }
                $outType = $legacy.GetType($t.FullName)
            }
            if (!$outType) { throw "Lost public type $t" }
            $members = @($outType.Methods | Where-Object { $_.IsPublic -or $_.IsFamily -or $_.IsFamilyOrAssembly } | ForEach-Object FullName)
            foreach ($method in $t.Methods) {
                if (!$method.IsPublic -and !$method.IsFamily -and !$method.IsFamilyOrAssembly) { continue }
                if ($method.FullName -cnotin $members) { throw "Lost public method $method" }
                if ($outType.Module -eq $legacy) { $shared++ } else { $count++ }
            }
        }
        "PASS System.Memory public and protected signatures, port $count, shared $shared"
    } finally { $original.Dispose(); $port.Dispose(); $legacy.Dispose() }
    $modern = (Get-ChildItem "$env:ProgramFiles/dotnet/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0" -Directory | Select-Object -Last 1).FullName
    $csc = "$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
    $flags = @($csc,'/nologo','/nostdlib','/noconfig','/optimize+','/unsafe-')
    $refs = @(Get-ChildItem "$modern/*.dll" | ForEach-Object { "/r:$($_.FullName)" })
    dotnet @flags @refs /unsafe+ "/out:$root/JsonDom.exe" tests/native/JsonDom.cs tests/native/MemoryApi.cs
    if ($LASTEXITCODE) { throw 'compile' }
    '{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}' | Set-Content "$root/JsonDom.runtimeconfig.json"
    dotnet "$root/JsonDom.exe" $Assets 10 > "$root/reference.txt"
    if ($LASTEXITCODE) { Get-Content "$root/reference.txt"; throw 'modern' }
    Get-Content "$root/reference.txt"
    $fx = "$env:WINDIR/Microsoft.NET/Framework/v2.0.50727"
    $ref = "${env:ProgramFiles(x86)}/Reference Assemblies/Microsoft/Framework/v3.5"
    $tool = 'src/bin/Release/net10.0/ILBackport.dll'
    $profile = @{Target='net35';References=@('System.Memory','System.Text.Json','System.Text.Encodings.Web',
        'Microsoft.Bcl.AsyncInterfaces','System.IO.Pipelines')}
    $profile | ConvertTo-Json | Set-Content "$dest/client.json"
    dotnet $tool "$root/JsonDom.exe" $dest $fx $ref "$dest/client.json"
    if ($LASTEXITCODE) { throw 'client' }
    'class Runner { static int Main(string[] args) => JsonDom.Main(args); }' | Set-Content "$root/Runner.cs"
    foreach ($arch in 'x86','x64') {
        dotnet @flags "/platform:$arch" "/r:$fx/mscorlib.dll" "/r:$dest/JsonDom.exe" "/out:$dest/$arch.exe" "$root/Runner.cs"
        if ($LASTEXITCODE) { throw 'host' }
        & "$dest/$arch.exe" $Assets 2 > "$root/$arch.txt"
        if ($LASTEXITCODE -or (Get-FileHash "$root/reference.txt").Hash -ne (Get-FileHash "$root/$arch.txt").Hash) {
            Get-Content "$root/$arch.txt"
            throw "Mismatch $arch"
        }
        "PASS JSON CLR 2 $arch"
    }
} finally { Pop-Location }
