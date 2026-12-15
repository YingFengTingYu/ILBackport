param([string]$Feed="$PSScriptRoot\out\feed",[string]$PhoneRefs="$PSScriptRoot\out\sdk\refs")
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$version = ([xml](Get-Content -Raw "$PSScriptRoot/build/ILBackport.Build.csproj")).Project.PropertyGroup.Version
$stage = (New-Item -Type Directory "$PSScriptRoot/out/addresses-$([guid]::NewGuid())").FullName
[IO.Compression.ZipFile]::ExtractToDirectory("$Feed/ILBackport.Build.$version.nupkg", "$stage/package")
$cli = "$stage/package/tools/net10.0/ILBackport.dll"
$modern = (Get-ChildItem "$env:ProgramFiles/dotnet/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0" -Directory | Select-Object -Last 1).FullName
$csc = "$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
$src = "$PSScriptRoot/tests/addresses"
$common = @($csc,'/nologo','/nostdlib','/noconfig','/unsafe+','/optimize+','/target:library',"/r:$modern/System.Runtime.dll")
function Invoke-Compiler([string[]]$Arguments) {
    dotnet @Arguments
    if ($LASTEXITCODE) {throw "Compiler failed: $Arguments"}
}
Invoke-Compiler ($common + @("/out:$stage/Lib.dll","$src/Library.cs"))
Invoke-Compiler ($common + @("/out:$stage/Caller.dll","/r:$stage/Lib.dll","$src/Caller.cs"))
foreach ($target in 'net35','wp7') {
    $dest = (New-Item -Type Directory "$stage/$target").FullName
    $runtime = if ($target -eq 'net35') { 'net35-safe' } else { $target }
    Copy-Item "$stage/package/tools/$runtime/Legacy.dll" $dest
    $core = $ref = (Resolve-Path $PhoneRefs).Path
    if ($target -eq 'net35') {
        $core = "$env:WINDIR\Microsoft.NET\Framework\v2.0.50727"
        $ref = "$([Environment]::GetFolderPath('ProgramFilesX86'))\Reference Assemblies\Microsoft\Framework\v3.5"
    }
    @{Target=$target; PointerSubset=@{Roots=@('Cells::Pair','Cells::Read','Cells::Write','Cells::Mixed','Cells::Word')}} |
        ConvertTo-Json -Depth 6 | Set-Content "$dest/lib.json"
    @{Target=$target; AddressImports=@{Cells='Cells'}; References=@('Lib')} |
        ConvertTo-Json -Depth 6 | Set-Content "$dest/caller.json"
    foreach ($name in 'Lib','Caller') {
        Invoke-Compiler @($cli,"$stage/$name.dll",$dest,$core,$ref,"$dest/$name.json")
    }
    if ($target -eq 'net35') {
        Invoke-Compiler @($csc,'/nologo','/nostdlib','/noconfig',"/out:$dest/check.exe","/r:$core/mscorlib.dll","/r:$dest/Caller.dll","$src/Check.cs")
        & "$dest/check.exe"
        if ($LASTEXITCODE) {throw "Address probe failed"}
    } else {
        Invoke-Compiler @($cli,'verify',$dest,$ref,'Legacy','Lib','Caller')
    }
}
