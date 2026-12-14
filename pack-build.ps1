param([string]$Feed="$PSScriptRoot\out\feed")
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $support = (New-Item -ItemType Directory -Path "out\pack-$([guid]::NewGuid().ToString('N'))").FullName
    $fx = "$env:WINDIR\Microsoft.NET\Framework\v2.0.50727"
    $ref = "$([Environment]::GetFolderPath('ProgramFilesX86'))\Reference Assemblies\Microsoft\Framework\v3.5"
    $csc = "$env:ProgramFiles\dotnet\sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
    $version = ([xml](Get-Content -Raw build/ILBackport.Build.csproj)).Project.PropertyGroup.Version
    dotnet build src -c Release --artifacts-path "$support\artifacts" -o "$support\tool" `
        "-p:Version=$version" -p:DebugType=None -p:DebugSymbols=false
    if ($LASTEXITCODE) { throw 'Could not build the converter' }

    # The tool only reads IL. Do not advertise the optional debugging and Rocks
    # assemblies from the full Cecil package in the staged runtime manifest.
    $manifest = "$support\tool\ILBackport.deps.json"
    $deps = Get-Content -Raw $manifest | ConvertFrom-Json -AsHashtable
    $libraries = $deps.targets[$deps.runtimeTarget.name]
    foreach ($key in @($libraries.Keys -like 'Mono.Cecil/*')) {
        $runtime = $libraries[$key].runtime
        foreach ($asset in @($runtime.Keys -match '/Mono\.Cecil\.(Mdb|Pdb|Rocks)\.dll$')) {
            $runtime.Remove($asset)
        }
    }
    $deps | ConvertTo-Json -Depth 20 | Set-Content -Encoding utf8 $manifest
    dotnet $csc /nologo /noconfig /nostdlib /optimize+ /langversion:12 /target:library /unsafe- `
        "/r:$fx\mscorlib.dll" "/r:$fx\System.dll" "/r:$fx\System.Xml.dll" "/r:$ref\System.Core.dll" `
        "/r:$ref\System.Xml.Linq.dll" "/out:$support\Legacy.dll" (Get-ChildItem runtime\*.cs).FullName
    if ($LASTEXITCODE) { throw 'Could not build the CLR 2 runtime' }
    dotnet pack build\ILBackport.Build.csproj -c Release "-p:SupportDir=$support" -o $Feed
    if ($LASTEXITCODE) { throw 'Could not pack ILBackport.Build' }
} finally { Pop-Location }
