param([string]$Feed="$PSScriptRoot/out/feed")
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$version = ([xml](Get-Content "$PSScriptRoot/build/ILBackport.Build.csproj" -Raw)).Project.PropertyGroup.Version
$root = (New-Item -ItemType Directory "$PSScriptRoot/out/public-api-$([guid]::NewGuid())").FullName
[IO.Compression.ZipFile]::ExtractToDirectory("$Feed/ILBackport.Build.$version.nupkg", "$root/package")
$tool = "$root/package/tools/net10.0/ILBackport.dll"
$dest = (New-Item -ItemType Directory "$root/net35").FullName
Copy-Item "$root/package/tools/net35/Legacy.dll" $dest
$fx = "$env:WINDIR/Microsoft.NET/Framework/v2.0.50727"
$ref = "${env:ProgramFiles(x86)}/Reference Assemblies/Microsoft/Framework/v3.5"
$modern = (Get-ChildItem "$env:ProgramFiles/dotnet/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0" -Directory | Select-Object -Last 1).FullName
$csc = "$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
$flags = @($csc,'/nologo','/noconfig','/nostdlib','/optimize+')
'public class Missing { public static int Call() => 99; }' | Set-Content "$root/Missing.cs"
dotnet @flags /target:library "/r:$modern/System.Runtime.dll" "/out:$root/Missing.dll" "$root/Missing.cs"
if ($LASTEXITCODE) { throw 'fixture' }
@'
public class Api
{
    public struct Data { public int Field; }
    protected class Nested { protected internal static int Read() => Hidden(); }
    static int Hidden() => 13;
    static int Reflection() => 29;
    private class Unreachable { public static int Skip() => Missing.Call(); }
#if BLOCK
    protected static int NewEntryPoint() => Missing.Call();
#endif
}
'@ | Set-Content "$root/Api.cs"
'{"Target":"net35","PublicApiRoots":true,"MethodRoots":["System.Int32 Api::Reflection()"]}' | Set-Content "$root/profile.json"
foreach ($mode in 'BLOCK','VALID') {
    dotnet @flags /target:library "/define:$mode" "/r:$modern/System.Runtime.dll" "/r:$root/Missing.dll" "/out:$root/Api.dll" "$root/Api.cs"
    if ($LASTEXITCODE) { throw 'compile' }
    dotnet $tool "$root/Api.dll" $dest $fx $ref "$root/profile.json"
    if ($mode -eq 'BLOCK') {
        if (!$LASTEXITCODE -or (Test-Path "$dest/Api.dll") -or !(Select-String -Path "$dest/Api.dll.report.json" -SimpleMatch 'Missing::Call')) {
            throw 'A new unsupported protected method must fail conversion'
        }
    } elseif ($LASTEXITCODE) { throw 'valid closure' }
}
@'
using System;
using System.Reflection;
class Client : Api
{
    sealed class Derived : Nested { public static int Invoke() => Read(); }
    static int Main()
    {
        if (Environment.Version.Major != 2) return 1;
        var data = new Data { Field = Derived.Invoke() };
        var reflected = typeof(Api).GetMethod("Reflection", BindingFlags.NonPublic | BindingFlags.Static);
        return data.Field + (int)reflected.Invoke(null, null) == 42 &&
            typeof(Api).GetNestedType("Unreachable", BindingFlags.NonPublic) == null ? 0 : 1;
    }
}
'@ | Set-Content "$root/Client.cs"
dotnet @flags "/r:$fx/mscorlib.dll" "/r:$dest/Api.dll" "/out:$dest/Client.exe" "$root/Client.cs"
if ($LASTEXITCODE) { throw 'client build' }
& "$dest/Client.exe"
if ($LASTEXITCODE) { throw 'client execution' }
"PASS CLR 2 public API, protected nested type, field-only struct, explicit reflection root and missing dependency. Evidence $root"
