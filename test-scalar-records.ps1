param([string]$Feed="$PSScriptRoot/out/feed")
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    $version=([xml](Get-Content build/ILBackport.Build.csproj -Raw)).Project.PropertyGroup.Version
    $root=(New-Item -Type Directory "out/scalars-$([guid]::NewGuid())").FullName
    "Evidence $root"
    [IO.Compression.ZipFile]::ExtractToDirectory("$Feed/ILBackport.Build.$version.nupkg","$root/pkg")
    $tool="$root/pkg/tools/net10.0/ILBackport.dll"
    $fx="$env:WINDIR/Microsoft.NET/Framework/v2.0.50727"
    $ref="$([Environment]::GetFolderPath('ProgramFilesX86'))/Reference Assemblies/Microsoft/Framework/v3.5"
    $pe="$([Environment]::GetFolderPath('ProgramFilesX86'))/Microsoft SDKs/Windows/v10.0A/bin/NETFX 4.8 Tools/PEVerify.exe"
    $csc="$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
    $flags=@($csc,'/nologo','/nostdlib','/noconfig','/optimize+','/unsafe-')
    $net10=(Get-ChildItem "$env:ProgramFiles/dotnet/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0" -Directory | Select-Object -Last 1).FullName
    $refs=@(Get-ChildItem "$net10/*.dll"|ForEach-Object { "/r:$($_.FullName)" })
    dotnet @flags @refs /target:library "/out:$root/Records.dll" tests/native/ScalarLibrary.cs
    if($LASTEXITCODE){throw 'Record owner build'}
    dotnet @flags @refs "/r:$root/Records.dll" "/out:$root/Client.exe" tests/native/ScalarClient.cs
    if($LASTEXITCODE){throw 'Client build'}
    '{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}'|Set-Content "$root/Client.runtimeconfig.json"
    dotnet "$root/Client.exe"
    if($LASTEXITCODE){throw 'Modern run'}
    $profile=@{ Target='net35'; AllowUnsafe=$false; ManagedScalarSnapshots=@('System.Boolean Checker::Check(T&)') }
    '{"Target":"net35","AllowUnsafe":false,"References":["Records"]}'|Set-Content "$root/client.json"
    foreach($export in $false,$true){
        $dest=(New-Item -Type Directory "$root/export-$export").FullName
        Copy-Item "$root/pkg/tools/net35-safe/Legacy.dll" $dest
        if($export){$profile.ManagedScalarRecords=@('Header')}
        $profile|ConvertTo-Json|Set-Content "$root/library.json"
        dotnet $tool "$root/Records.dll" $dest $fx $ref "$root/library.json"
        if($LASTEXITCODE){throw 'Convert record owner'}
        dotnet $tool "$root/Client.exe" $dest $fx $ref "$root/client.json" *> "$dest/conversion.log"
        $status=$LASTEXITCODE
        Get-Content "$dest/conversion.log"
        if(!$export){
            if(!$status -or (Test-Path "$dest/Client.exe") -or !(Select-String "$dest/conversion.log" -Pattern 'convert its defining assembly with ManagedScalarRecords')){
                throw 'Expected missing writer diagnostic'
            }
            continue
        }
        if($status){throw 'Client conversion'}
        foreach($file in 'Records.dll','Client.exe'){
            $report=Get-Content "$dest/$file.report.json" -Raw|ConvertFrom-Json -AsHashtable
            $expected=@('Header')
            if($file -eq 'Client.exe'){
                $name=$report.ScalarSpecializations['Packet`1<System.Int32>']
                if(!$name -or $report.ScalarSpecializations.Count -ne 1){throw 'Specialization count'}
                $expected=@('Alias','Message','Packet`1',$name)
            }
            if($report.AllowUnsafe -or (Compare-Object $expected $report.GeneratedScalarRecords)){throw "Unexpected writers in $file"}
            if(Test-Path $pe){
                & $pe "$dest/$file" /nologo
                if($LASTEXITCODE){throw "PEVerify $file"}
            }
        }
        foreach($arch in 'x86','x64'){
            $source='class Host { static int Main(){System.Console.WriteLine("CLR {0}, pointer bytes {1}",System.Environment.Version,System.IntPtr.Size);return System.Environment.Version.Major == 2 ? Client.Main() : 4;} }'
            $source|Set-Content "$dest/Host.cs"
            dotnet @flags "/platform:$arch" "/r:$fx/mscorlib.dll" "/r:$dest/Client.exe" "/out:$dest/Host-$arch.exe" "$dest/Host.cs"
            if($LASTEXITCODE){throw "Host build $arch"}
            & "$dest/Host-$arch.exe"
            if($LASTEXITCODE){throw "Host run $arch"}
        }
    }
} finally { Pop-Location }
