param(
    [Parameter(Mandatory)][string]$Iso,
    [string]$SevenZip = "$env:ProgramFiles\7-Zip\7z.exe",
    [string]$Destination = "$PSScriptRoot\out\sdk\refs"
)
$ErrorActionPreference = 'Stop'
if ((Get-FileHash $Iso -Algorithm SHA1).Hash -ne '23e7c21261db3f97ba925e4e5e4fcc748e2d23dc') {
    throw 'Expected the original English WPSDKv71_en1.iso.'
}
$stage = "$PSScriptRoot\out\sdk\wp71"
$null = New-Item -Type Directory -Force $stage,$Destination
& $SevenZip e -tUdf $Iso -y "-o$stage" 'WCU\WindowsPhone\WPSDK_en.cab' 'WCU\WindowsPhone\WindowsPhoneExtensions.msi'
if ($LASTEXITCODE) { throw 'ISO extraction failed' }
& $SevenZip e "$stage\WPSDK_en.cab" -y "-o$stage" 'FL_NetCF.mscorlib.dll.*' 'FL_NetCF.System.dll.*' 'FL_NetCF.System.Core.dll.*' 'FL_NetCF.System.Xml.dll.*' 'FL_NetCF.System.Xml.Linq.dll.*' 'FL_SL.RefAsm.System.Windows.dll.*'
if ($LASTEXITCODE) { throw 'Phone framework extraction failed' }
& $SevenZip e "$stage\WindowsPhoneExtensions.msi" -y "-o$stage" 'Wm7*Refresh1_dll_File'
if ($LASTEXITCODE) { throw 'XNA extraction failed' }
Get-ChildItem -File -Path "$stage\FL_*","$stage\Wm7*" | ForEach-Object {
    $name = [Reflection.AssemblyName]::GetAssemblyName($_.FullName).Name
    Copy-Item -LiteralPath $_.FullName -Destination "$Destination\$name.dll" -Force
}
