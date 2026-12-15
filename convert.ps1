[CmdletBinding()]
param(
    [Parameter(Mandatory,Position=0)][string]$Assembly,
    [Parameter(Mandatory,Position=1)][string]$Output,
    [Parameter(Mandatory,Position=2)][ValidateSet('net35','wp7','netstandard2.0','netstandard2.1')][string]$Target,
    [Nullable[bool]]$AllowUnsafe,
    [string]$PhoneRefs = "$PSScriptRoot\out\sdk\refs",
    [string[]]$Reference = @(),
    [string[]]$Include = @(),
    [string[]]$Exclude = @(),
    [hashtable]$TypeMap = @{},
    [hashtable]$RedirectCalls = @{},
    [hashtable]$OmitMembers = @{},
    [string]$PointerSubset,
    [string[]]$FixedCalls = @(),
    [switch]$UnsignedCopy,
    [switch]$CompatibleOnly,
    [switch]$DropResources
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
function Invoke-BackportDotnet([string[]]$Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE) { throw "Conversion failed. See $Output for diagnostics." }
}
$managed = $Target -eq 'wp7' -or $PointerSubset -or $FixedCalls.Count -ne 0
if ($null -eq $AllowUnsafe) { $AllowUnsafe = !$managed }
if ($AllowUnsafe -and $managed) { throw 'WP7 and managed-address profiles require -AllowUnsafe:$false' }
$source = Get-Item -LiteralPath $Assembly
$Output = (New-Item -ItemType Directory -Force -Path $Output).FullName
if ($source.DirectoryName -eq $Output) { throw 'Use a separate output directory to preserve the original assembly.' }
$sdk = "$env:ProgramFiles\dotnet"
$csc = "$sdk\sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
$flags = @($csc,'/nologo','/noconfig','/nostdlib','/unsafe-','/optimize+','/langversion:12','/target:library',"/out:$Output\Legacy.dll")
$project = "$PSScriptRoot\src"
Invoke-BackportDotnet @('build',$project,'-c','Release',"-p:StandardRefs=$($Target -eq 'netstandard2.0')")
if ($Target -eq 'netstandard2.0') {
    $cache = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$env:USERPROFILE\.nuget\packages" }
    $core = "$cache\netstandard.library\2.0.3\build\netstandard2.0\ref"
    $refs = "$cache\system.memory\4.6.3\lib\netstandard2.0"
    $flags += @('/define:NETSTANDARD2_0',"/r:$core\netstandard.dll","/r:$refs\System.Memory.dll")
} elseif ($Target -eq 'netstandard2.1') {
    $core = $refs = (Get-ChildItem "$sdk/packs/NETStandard.Library.Ref/2.1.*/ref/netstandard2.1" -Directory | Select-Object -Last 1).FullName
    $flags += @('/define:NETSTANDARD2_1',"/r:$core/netstandard.dll")
} else {
    if ($Target -eq 'wp7') {
        $core = $refs = (Resolve-Path $PhoneRefs).Path
        $flags += @('/define:WP7',"/r:$core\System.Net.dll")
    } else {
        if ($AllowUnsafe) { $flags += @('/unsafe+', '/define:NATIVE_SPANS') }
        $core = "$env:WINDIR\Microsoft.NET\Framework\v2.0.50727"
        $refs = "$([Environment]::GetFolderPath('ProgramFilesX86'))\Reference Assemblies\Microsoft\Framework\v3.5"
    }
    $flags += @("/r:$core\mscorlib.dll","/r:$core\System.dll","/r:$core\System.Xml.dll","/r:$refs\System.Core.dll","/r:$refs\System.Xml.Linq.dll")
}
if ($AllowUnsafe -and $Target.StartsWith('netstandard')) { $flags += @('/unsafe+', '/define:NATIVE_ALLOC') }
Invoke-BackportDotnet ($flags + (Get-ChildItem "$PSScriptRoot\runtime\*.cs").FullName)
$profile = Get-Content -LiteralPath "$PSScriptRoot\profiles\$Target.json" -Raw | ConvertFrom-Json -AsHashtable
$profile.AllowUnsafe = $AllowUnsafe
$profile.UnsignedCopy = $UnsignedCopy.IsPresent
$profile.CompatibleOnly = $CompatibleOnly.IsPresent
$profile.DropResources = $DropResources.IsPresent
$profile.Include = $Include
$profile.Exclude = $Exclude
$profile.RedirectCalls = $RedirectCalls
$profile.OmitMembers = $OmitMembers
$profile.FixedCalls = $FixedCalls
if ($PointerSubset) { $profile.PointerSubset = Get-Content -LiteralPath $PointerSubset -Raw | ConvertFrom-Json -AsHashtable }
foreach ($name in $TypeMap.Keys) { $profile.Types[$name] = $TypeMap[$name] }
$profile.References = @($Reference | ForEach-Object {
    $item = Get-Item -LiteralPath $_
    if ($item.DirectoryName -ne $Output) { Copy-Item -LiteralPath $item.FullName -Destination $Output -Force }
    $item.BaseName
})
$config = "$Output\$($source.Name).profile.json"
$profile | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $config -Encoding utf8
Invoke-BackportDotnet @("$project\bin\Release\net10.0\ILBackport.dll",$source.FullName,$Output,$core,$refs,$config)
