param([string]$WindEngine="$PSScriptRoot\..\WindEngine")
Push-Location $PSScriptRoot
try {
    . .\tests\d3d9\common.ps1
    $root = (New-Item -ItemType Directory -Path "out\dx-$([guid]::NewGuid().ToString('N'))").FullName
    Write-Host "Evidence $root"
    $src = Export-Engine $WindEngine $root
    dotnet build "$src\$d9" -c Release -p:NuGetAudit=false -p:EnableSourceControlManagerQueries=false "-p:SourceRevisionId=$sha"
    Assert-Exit 'modern D3D9'
    $modern="$src\$d9\bin\Release\net10.0-windows"
    $legacy="$root\net35"
    & .\tests\d3d9\support.ps1 $src $legacy
    dotnet $csc /nologo /noconfig /nostdlib /unsafe+ /optimize+ $refs /target:library "/out:$root\NativeProbe.dll" tests/d3d9/NativeProbe.cs
    Assert-Exit 'native probe'
    dotnet $tool "$root\NativeProbe.dll" $legacy $fx $ref net35
    if (!$LASTEXITCODE -or (Test-Path "$legacy\NativeProbe.dll")) { throw "Default profile accepted unmanaged IL" }
    dotnet $tool "$root\NativeProbe.dll" $legacy $fx $ref tests/d3d9/native.json
    Assert-Exit 'opt-in native probe'
    foreach ($arch in 'x86','x64') {
        dotnet $csc @common /unsafe- "/platform:$arch" "/r:$legacy\NativeProbe.dll" "/out:$legacy\Host-$arch.exe" tests/d3d9/ProbeHost.cs
        Assert-Exit "probe host $arch"
        & "$legacy\Host-$arch.exe" $(if ($arch -eq 'x86') {32} else {64}) | Tee-Object "$root\probe-$arch.log"
        Assert-Exit "stdcall $arch"
    }
    dotnet $tool "$modern\WindEngine.dll" $legacy $fx $ref profiles/d3d9-core.json
    Assert-Exit 'Core'
    dotnet $tool "$modern\WindEngine.Graphics.Direct3D9.dll" $legacy $fx $ref profiles/d3d9.json
    Assert-Exit 'D3D9'
    Test-Render $modern $legacy $root
} finally { Pop-Location }
