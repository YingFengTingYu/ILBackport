param([string]$Engine,[string]$Destination)
$legacy = (New-Item -ItemType Directory -Path $Destination -Force).FullName
dotnet build src -c Release
Assert-Exit 'compiler'
dotnet $csc @common /target:library /unsafe- "/out:$legacy\Legacy.dll" (Get-ChildItem runtime\*.cs).FullName
if($LASTEXITCODE){throw 'legacy'}
dotnet $csc @common /target:library /unsafe+ "/r:$legacy\Legacy.dll" "/out:$legacy\ILBackport.Desktop.dll" desktop/Interop.cs
if($LASTEXITCODE){throw 'helper'}
dotnet $csc @common /target:library /unsafe- "/r:$legacy\Legacy.dll" "/out:$legacy\Levels.dll" flipside/Levels.cs
Assert-Exit 'level adapter'
& .\build-dependencies.ps1 net35 -WindEngine $Engine -Output $legacy -PngOnly
