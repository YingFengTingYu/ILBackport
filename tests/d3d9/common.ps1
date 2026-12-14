$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$fx = "$env:WINDIR\Microsoft.NET\Framework\v2.0.50727"
$ref = "$([Environment]::GetFolderPath('ProgramFilesX86'))\Reference Assemblies\Microsoft\Framework\v3.5"
$csc = "$env:ProgramFiles\dotnet\sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
$tool = "$pwd\src\bin\Release\net10.0\ILBackport.dll"
$sha = "e10c37661b71feff7247a66dbb97fcf90dc7f88b"
$d9 = 'src\graphics\WindEngine.Graphics.Direct3D9'
$net10=(Get-ChildItem "$env:ProgramFiles\dotnet\packs\Microsoft.NETCore.App.Ref\10.*" -Directory | Sort-Object LastWriteTime |Select-Object -Last 1).FullName
$refs=@(Get-ChildItem "$net10/ref/net10.0/*.dll" | ForEach-Object {"/r:$($_.FullName)"})
function Assert-Exit([string]$stage) { if ($LASTEXITCODE) { throw "$stage failed ($LASTEXITCODE)" } }
function Export-Engine([string]$WindEngine, [string]$here) {
    $snapshot = Join-Path $here 'WindEngine'
    New-Item -ItemType Directory -Path $snapshot | Out-Null
    git -C $WindEngine archive -o "$here\source.tar" $sha src build 'Directory.*' licenses/components/StbImageSharp
    Assert-Exit 'git archive e10c376'
    tar -xf "$here\source.tar" -C $snapshot
    Assert-Exit 'extract e10c376'
    return $snapshot
}
$common=@('/nologo','/noconfig','/nostdlib','/optimize+','/langversion:12',"/r:$fx\mscorlib.dll","/r:$fx\System.dll","/r:$ref\System.Core.dll","/r:$fx\System.Xml.dll","/r:$ref\System.Xml.Linq.dll")
function Build-Render([string]$dir,[string]$arch,[string[]]$reference) {
    dotnet $csc /nologo /noconfig /nostdlib /unsafe- /optimize+ "/platform:$arch" $reference "/r:$dir\WindEngine.dll" "/r:$dir\WindEngine.Graphics.Direct3D9.dll" "/out:$dir\Render-$arch.exe" tests/d3d9/RenderHost.cs
    if ($LASTEXITCODE) {throw "Compile $dir"}
}
$win=(Get-ChildItem "$env:ProgramFiles\dotnet\packs\Microsoft.WindowsDesktop.App.Ref\10.*" -Directory|Sort-Object LastWriteTime|Select-Object -Last 1).FullName
$desktopRefs=@(Get-ChildItem "$win\ref\net10.0\*.dll"|Where-Object { $_.Name -match '^(System.Private.Windows.*|System.Drawing.Common|System.Windows.Forms(.Primitives)?)\.dll$' }|ForEach-Object {"/r:$($_.FullName)"})
function Test-Render([string]$source, [string]$legacy, [string]$root) {
$normalRefs=($common |Where-Object {$_ -like '/r:*'})+@("/r:$fx\System.Windows.Forms.dll","/r:$fx\System.Drawing.dll","/r:$legacy\Legacy.dll")
$modern = "$root\modern"
New-Item -ItemType Directory -Path $modern -Force | Out-Null
foreach ($a in 'WindEngine','WindEngine.Graphics.Direct3D9') { Copy-Item "$source\$a.dll" $modern }
Build-Render $modern x64 ($refs+$desktopRefs)
'{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.WindowsDesktop.App","version":"10.0.0"}}}'| Set-Content "$modern\Render-x64.runtimeconfig.json"
Push-Location $modern
try {
    dotnet .\Render-x64.exe 10 64 2>&1 | Tee-Object "$root\modern.log"
    Assert-Exit 'Modern 2D'
    $expected = (Get-FileHash abgr.bin).Hash
} finally { Pop-Location }
foreach ($arch in 'x86','x64') {
    $dir = "$root\$arch"
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    Copy-Item "$legacy\*.dll" $dir
    if (Get-ChildItem "$dir\SharpDX*.dll") { throw 'Unexpected SharpDX dependency' }
    Build-Render $dir $arch ($normalRefs | ForEach-Object { $_.Replace($legacy,$dir) })
    Push-Location $dir
    try {
        & ".\Render-$arch.exe" 2 $(if ($arch -eq 'x86') {32} else {64}) 2>&1 | Tee-Object "$root\$arch.log"
        Assert-Exit "CLR 2 $arch"
        if ((Get-FileHash abgr.bin).Hash -ne $expected) {throw "D3D9 pixel mismatch $arch"}
        Write-Host "PASS $arch Direct3D9 $expected"
    } finally { Pop-Location }
}
}
