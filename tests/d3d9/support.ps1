param([string]$Engine,[string]$Destination,[string]$Runtime)
$legacy = (New-Item -ItemType Directory -Path $Destination -Force).FullName
dotnet build src -c Release
Assert-Exit 'compiler'
if ($Runtime) {
    Copy-Item -LiteralPath $Runtime -Destination "$legacy\Legacy.dll"
} else {
    dotnet $csc @common /target:library /unsafe+ /define:NATIVE_SPANS "/out:$legacy\Legacy.dll" (Get-ChildItem runtime\*.cs).FullName
    Assert-Exit 'legacy'
}
dotnet $csc @common /target:library /unsafe+ "/r:$legacy\Legacy.dll" "/out:$legacy\ILBackport.Desktop.dll" desktop/Interop.cs
if($LASTEXITCODE){throw 'helper'}
& .\build-dependencies.ps1 net35 -WindEngine $Engine -Output $legacy -PngOnly
