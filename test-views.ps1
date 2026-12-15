param([string]$PhoneRefs="$PSScriptRoot/out/sdk/refs")
$ErrorActionPreference = 'Stop'
$dir = (New-Item -Type Directory "$PSScriptRoot/out/views-$([guid]::NewGuid())").FullName
$csc = "$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
$modern = (Get-ChildItem "$env:ProgramFiles/dotnet/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0" -Directory | Select-Object -Last 1).FullName
$flags = @($csc,'/nologo','/nostdlib','/noconfig','/unsafe-','/optimize+',"$PSScriptRoot/tests/addresses/Views.cs")
dotnet @flags /define:MODERN "/r:$modern/System.Runtime.dll" "/r:$modern/System.Memory.dll" "/r:$modern/System.Console.dll" "/out:$dir/Modern.dll"
if ($LASTEXITCODE) { throw 'modern compile' }
'{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}' | Set-Content "$dir/Modern.runtimeconfig.json"
dotnet "$dir/Modern.dll"
if ($LASTEXITCODE) { throw 'modern probe' }
$fx = "$env:WINDIR/Microsoft.NET/Framework/v2.0.50727"
dotnet @flags "/r:$fx/mscorlib.dll" "/out:$dir/Classic.exe"
if ($LASTEXITCODE) { throw 'classic compile' }
& "$dir/Classic.exe"
if ($LASTEXITCODE) { throw 'CLR 2 probe' }
dotnet @flags /target:library /define:PHONE "/r:$PhoneRefs/mscorlib.dll" "/out:$dir/Phone.dll"
if ($LASTEXITCODE) { throw 'phone compile' }
"PASS WP7 SDK compile only. Evidence $dir"
