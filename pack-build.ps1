param([string]$Feed="$PSScriptRoot\out\feed")
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $support = (New-Item -ItemType Directory -Path "out\pack-$([guid]::NewGuid().ToString('N'))").FullName
    $fx = "$env:WINDIR\Microsoft.NET\Framework\v2.0.50727"
    $ref = "$([Environment]::GetFolderPath('ProgramFilesX86'))\Reference Assemblies\Microsoft\Framework\v3.5"
    $csc = "$env:ProgramFiles\dotnet\sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
    dotnet build src -c Release
    if ($LASTEXITCODE) { throw 'Could not build the converter' }
    dotnet $csc /nologo /noconfig /nostdlib /optimize+ /langversion:12 /target:library /unsafe- `
        "/r:$fx\mscorlib.dll" "/r:$fx\System.dll" "/r:$fx\System.Xml.dll" "/r:$ref\System.Core.dll" `
        "/r:$ref\System.Xml.Linq.dll" "/out:$support\Legacy.dll" (Get-ChildItem runtime\*.cs).FullName
    if ($LASTEXITCODE) { throw 'Could not build the CLR 2 runtime' }
    dotnet pack build\ILBackport.Build.csproj -c Release "-p:SupportDir=$support" -o $Feed
    if ($LASTEXITCODE) { throw 'Could not pack ILBackport.Build' }
} finally { Pop-Location }
