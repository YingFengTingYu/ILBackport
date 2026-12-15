param([string]$PhoneRefs="$PSScriptRoot/out/sdk/refs")
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    $root = (New-Item -Type Directory "out/inline-$([guid]::NewGuid())").FullName
    "Evidence $root"
    $modern = (Get-ChildItem "$env:ProgramFiles/dotnet/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0" -Directory | Select-Object -Last 1).FullName
    $tool = 'src/bin/Release/net10.0/ILBackport.dll'
    $csc = "$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
    $flags = @($csc,'/nologo','/nostdlib','/noconfig','/optimize+','/unsafe-')
    foreach ($name in 'Local','Escape','Unknown') {
        dotnet @flags /target:library "/define:$($name.ToUpperInvariant())" "/r:$modern/System.Runtime.dll" "/out:$root/$name.dll" tests/addresses/Inline.cs
        if ($LASTEXITCODE) { throw 'compile' }
    }
    foreach ($mode in 'safe','native','wp7') {
        $dest = "$root/$mode"
        $fx = "$env:WINDIR/Microsoft.NET/Framework/v2.0.50727"
        $ref = "${env:ProgramFiles(x86)}/Reference Assemblies/Microsoft/Framework/v3.5"
        $target = 'net35'
        if ($mode -eq 'wp7') { $target = 'wp7'; $fx = $ref = $PhoneRefs }
        & ./convert.ps1 "$root/Local.dll" $dest $target -AllowUnsafe:($mode -eq 'native') -PhoneRefs $PhoneRefs
        Add-Type -Path src/bin/Release/net10.0/Mono.Cecil.dll
        $module = [Mono.Cecil.ModuleDefinition]::ReadModule("$dest/Local.dll")
        try {
            foreach ($method in $module.GetType('LocalViews').Methods | Where-Object Name -in 'Run','Loop','Literals') {
                $il = $method.Body.Instructions -join "`n"
                if ($mode -eq 'native') {
                    if ($il -notmatch 'conv\.u' -or $il -notmatch 'System.Void\*,System.Int32' -or $il -match 'RentInline') { throw "No native view $method" }
                } elseif ($il -notmatch 'RentInline' -or $il -notmatch 'ReturnInline' -or $method.Body.ExceptionHandlers.Count -ne 1) {
                    throw "No protected rental $method"
                }
            }
        } finally { $module.Dispose() }
        if ($mode -ne 'wp7') {
            foreach ($arch in 'x86','x64') {
                dotnet @flags "/platform:$arch" "/r:$fx/mscorlib.dll" "/r:$dest/Local.dll" "/out:$dest/$arch.exe" tests/addresses/InlineHost.cs
                if ($LASTEXITCODE) { throw 'host' }
                & "$dest/$arch.exe" $mode
                if ($LASTEXITCODE) { throw "Failed $mode $arch exit=$LASTEXITCODE" }
            }
        } else {
            dotnet $tool verify $dest $PhoneRefs Legacy Local
            if ($LASTEXITCODE) { throw 'WP7 SDK' }
        }
        dotnet $tool "$root/Escape.dll" $dest $fx $ref $target "--allow-unsafe=$($mode -eq 'native')"
        if (!$LASTEXITCODE -or !(Select-String -SimpleMatch 'Unsupported InlineArrayAsSpan in Escape' "$dest/Escape.dll.report.json")) {
            throw "Unexpected success or wrong failure on field escape ($mode)"
        }
        dotnet $tool "$root/Unknown.dll" $dest $fx $ref $target "--allow-unsafe=$($mode -eq 'native')"
        if (!$LASTEXITCODE -or !(Select-String -SimpleMatch 'Unsupported InlineArrayAsSpan in Borrow' "$dest/Unknown.dll.report.json")) {
            throw "Unexpected success or wrong failure on unproven writer ($mode)"
        }
    }
} finally { Pop-Location }
