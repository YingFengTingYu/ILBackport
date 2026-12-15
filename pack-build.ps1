param([string]$PhoneRefs="$PSScriptRoot\out\sdk\refs", [string]$Feed="$PSScriptRoot\out\feed")
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $support = (New-Item -ItemType Directory -Path "out\pack-$([guid]::NewGuid().ToString('N'))").FullName
    $fx = "$env:WINDIR\Microsoft.NET\Framework\v2.0.50727"
    $ref = "$([Environment]::GetFolderPath('ProgramFilesX86'))\Reference Assemblies\Microsoft\Framework\v3.5"
    $csc = "$env:ProgramFiles\dotnet\sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
    $version = ([xml](Get-Content -Raw build/ILBackport.Build.csproj)).Project.PropertyGroup.Version
    dotnet build src -c Release --artifacts-path "$support\artifacts" -o "$support\tool" `
        "-p:Version=$version" -p:DebugType=None -p:DebugSymbols=false
    if ($LASTEXITCODE) { throw 'Could not build the converter' }

    # The tool only reads IL. Do not advertise the optional debugging and Rocks
    # assemblies from the full Cecil package in the staged runtime manifest.
    $manifest = "$support\tool\ILBackport.deps.json"
    $deps = Get-Content -Raw $manifest | ConvertFrom-Json -AsHashtable
    $libraries = $deps.targets[$deps.runtimeTarget.name]
    foreach ($key in @($libraries.Keys -like 'Mono.Cecil/*')) {
        $runtime = $libraries[$key].runtime
        foreach ($asset in @($runtime.Keys -match '/Mono\.Cecil\.(Mdb|Pdb|Rocks)\.dll$')) {
            $runtime.Remove($asset)
        }
    }
    $deps | ConvertTo-Json -Depth 20 | Set-Content -Encoding utf8 $manifest
    $desktop = @($csc,'/nologo','/noconfig','/nostdlib','/optimize+','/langversion:12','/target:library',
        "/r:$fx\mscorlib.dll","/r:$fx\System.dll","/r:$fx\System.Xml.dll","/r:$ref\System.Core.dll","/r:$ref\System.Xml.Linq.dll")
    $safe = (New-Item -Type Directory "$support/safe").FullName
    dotnet @desktop /unsafe- "/out:$safe/Legacy.dll" (Get-ChildItem runtime/*.cs).FullName
    if ($LASTEXITCODE) { throw 'Could not build the managed CLR 2 runtime' }
    dotnet @desktop /unsafe+ /define:NATIVE_SPANS "/out:$support/Legacy.dll" (Get-ChildItem runtime/*.cs).FullName
    if ($LASTEXITCODE) { throw 'Could not build the native-span CLR 2 runtime' }
    dotnet @desktop /unsafe- "/r:$support/Legacy.dll" "/out:$support/ILBackport.WebSockets.dll" ports/WebSockets/ClientWebSocket.cs
    if ($LASTEXITCODE) { throw 'Could not build the optional binary WebSocket transport' }
    dotnet build ports/Zstd -c Release --artifacts-path "$support/artifacts" -o "$support/zstd"
    if ($LASTEXITCODE) { throw 'Could not build the Zstandard decoder' }
    dotnet "$support/tool/ILBackport.dll" "$support/zstd/ILBackport.Zstd.dll" $support $fx $ref net35
    if ($LASTEXITCODE) { throw 'Could not convert the native-span Zstandard decoder' }
    $sdk = (Resolve-Path -LiteralPath $PhoneRefs).Path
    if ([Reflection.AssemblyName]::GetAssemblyName("$sdk/mscorlib.dll").Version.ToString() -ne '2.0.5.0') {
        throw 'Windows Phone 7.1 SDK references are required to build the package.'
    }
    $phone = (New-Item -Type Directory "$support/phone").FullName
    $refs = 'mscorlib','System','System.Core','System.Net','System.Xml','System.Xml.Linq' | ForEach-Object { "/r:$sdk/$_.dll" }
    dotnet $csc /nologo /noconfig /nostdlib /optimize+ /langversion:12 /target:library /unsafe- /define:WP7 `
        @refs "/out:$phone/Legacy.dll" (Get-ChildItem runtime/*.cs).FullName
    if ($LASTEXITCODE) { throw 'Could not build the WP7 runtime' }
    dotnet $csc /nologo /noconfig /nostdlib /optimize+ /langversion:12 /target:library /unsafe- /define:WP7 `
        @refs "/r:$phone/Legacy.dll" "/out:$phone/ILBackport.WebSockets.dll" (Get-ChildItem ports/WebSockets/*.cs).FullName
    if ($LASTEXITCODE) { throw 'Could not build the WP7 socket transport' }
    dotnet $csc /nologo /noconfig /nostdlib /optimize+ /langversion:12 /target:library /unsafe- /define:WP7 `
        @refs "/r:$phone/Legacy.dll" "/out:$phone/ILBackport.PhoneJson.dll" (Get-ChildItem ports/PhoneJson/*.cs).FullName
    if ($LASTEXITCODE) { throw 'Could not build the WP7 generated JSON adapter' }
    & ./build-dependencies.ps1 -Target wp7 -PhoneRefs $sdk -Output $phone -SkipAudio -SkipOutlineAdapter -PackageRuntime -Converter "$support/tool/ILBackport.dll"
    dotnet "$support/tool/ILBackport.dll" verify $phone $sdk (Get-ChildItem "$phone/*.dll").BaseName
    if ($LASTEXITCODE) { throw 'WP7 runtime verification failed' }
    dotnet pack build\ILBackport.Build.csproj -c Release "-p:SupportDir=$support" -o $Feed
    if ($LASTEXITCODE) { throw 'Could not pack ILBackport.Build' }
} finally { Pop-Location }
