[CmdletBinding()]
param([Parameter(Mandatory)][string]$Output)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$dest = (New-Item -ItemType Directory -Force $Output).FullName
Push-Location $PSScriptRoot
try {
    $cache = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$env:USERPROFILE/.nuget/packages" }
    $fx = "$env:WINDIR/Microsoft.NET/Framework/v2.0.50727"
    $ref = "${env:ProgramFiles(x86)}/Reference Assemblies/Microsoft/Framework/v3.5"
    $tool = 'src/bin/Release/net10.0/ILBackport.dll'
    $csc = "$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
    $flags = @($csc,'/nologo','/noconfig','/nostdlib','/optimize+','/langversion:12','/target:library','/unsafe+','/define:NATIVE_SPANS',
        "/r:$fx/mscorlib.dll","/r:$fx/System.dll","/r:$fx/System.Xml.dll","/r:$ref/System.Core.dll","/r:$ref/System.Xml.Linq.dll")
    dotnet build src -c Release -p:JsonRefs=true
    if ($LASTEXITCODE) { throw 'compiler' }
    $stage = (New-Item -ItemType Directory "out/json-build-$([guid]::NewGuid())").FullName
    dotnet @flags "/out:$stage/Legacy.dll" (Get-ChildItem runtime/*.cs).FullName
    if ($LASTEXITCODE) { throw 'runtime' }
    $inputs = @(
        @('System.Text.Encodings.Web','10.0.16','enc'),
        @('System.Memory','4.6.3','memory'),
        @('Microsoft.Bcl.AsyncInterfaces','10.0.16','enc'),
        @('System.IO.Pipelines','10.0.16','pipe'),
        @('System.Text.Json','10.0.16','serializer')
    )
    foreach ($entry in $inputs) {
        $name, $version, $profile = $entry
        $source = "$cache/$($name.ToLowerInvariant())/$version/lib/net462/$name.dll"
        "$source $((Get-FileHash $source).Hash)"
        dotnet $tool $source $stage $fx $ref "profiles/json-net35/$profile.json"
        if ($LASTEXITCODE) { throw "Failed $name, see $stage" }
    }
    Get-ChildItem $stage -File | Copy-Item -Destination $dest -Force
} finally { Pop-Location }
