param([string]$WindEngine="$PSScriptRoot\..\WindEngine",[string]$Feed="$PSScriptRoot\out\feed")
Push-Location $PSScriptRoot
try {
    . .\tests\d3d9\common.ps1
    $here = (New-Item -ItemType Directory -Path "out\pack-$([guid]::NewGuid().ToString('N'))").FullName
    $src = Export-Engine $WindEngine $here
    dotnet restore "$src\src\WindEngine" -p:NuGetAudit=false
    Assert-Exit 'Core support inputs'
    & .\tests\d3d9\support.ps1 $src "$here\support"
    dotnet pack build\ILBackport.Build.csproj -c Release "-p:SupportDir=$here\support" -o $Feed
    Assert-Exit 'ILBackport.Build'
} finally { Pop-Location }
