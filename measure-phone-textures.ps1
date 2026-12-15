# Compare two test-phone-core.ps1 evidence directories built from the same DLL.
param([Parameter(Mandatory)][string]$Baseline, [Parameter(Mandatory)][string]$Current)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if ((Get-FileHash "$Baseline/modern/WindEngine.dll").Hash -ne (Get-FileHash "$Current/modern/WindEngine.dll").Hash) {
    throw 'Use identical modern Core inputs'
}
$root=(New-Item -Type Directory "$PSScriptRoot/out/texture-cost-$([guid]::NewGuid())").FullName
"Evidence $root"
$fx="$env:WINDIR/Microsoft.NET/Framework/v2.0.50727"
$ref="$([Environment]::GetFolderPath('ProgramFilesX86'))/Reference Assemblies/Microsoft/Framework/v3.5"
$csc="$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll"
$flags=@($csc,'/nologo','/nostdlib','/noconfig','/optimize+','/unsafe-',"$PSScriptRoot/tests/native/TextureCost.cs")
$net10=(Get-ChildItem "$env:ProgramFiles/dotnet/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0" -Directory | Select-Object -Last 1).FullName
$refs=@(Get-ChildItem "$net10/*.dll"|ForEach-Object { "/r:$($_.FullName)" })
$inputs=[ordered]@{Baseline=$Baseline; Current=$Current}
foreach ($key in $inputs.Keys) {
    $source=$inputs[$key]
    $test=(New-Item -Type Directory "$root/$key").FullName
    Copy-Item "$source/rebound/*.dll" $test
    $lib=@("/r:$test/WindEngine.dll","/r:port=$test/Legacy.dll")
    dotnet @flags @refs @lib /define:MODERN "/out:$test/Measure.dll"
    if($LASTEXITCODE){throw 'Allocation probe build'}
    Copy-Item "$source/modern/Probe.runtimeconfig.json" "$test/Measure.runtimeconfig.json"
    foreach($arch in 'x64','x86'){
        dotnet @flags @lib "/platform:$arch" "/r:$fx/mscorlib.dll" "/r:$fx/System.dll" "/r:$ref/System.Core.dll" "/out:$test/$arch.exe"
        if($LASTEXITCODE){throw "Build $arch"}
    }
}
$hashes=@{}
foreach ($arch in 'x86','x64','net10') {
    foreach ($key in $inputs.Keys) {
        $test="$root/$key"
        $lines=if($arch -eq 'net10'){dotnet "$test/Measure.dll"}else{& "$test/$arch.exe"}
        if($LASTEXITCODE -or $lines.Count -ne 10){throw "Measurement failed $arch $key"}
        $rows=$lines | ConvertFrom-Csv -Header Version,PointerSize,Format,Milliseconds,BytesPerDecode,Gen0,Gen2,SHA256
        $rows | Export-Csv "$test/$arch.csv"
        foreach ($row in $rows) {
            if($arch -ne 'net10' -and (!$row.Version.StartsWith('2.') -or ($row.PointerSize -eq '4') -ne ($arch -eq 'x86'))){throw 'Unexpected CLR'}
            if($hashes.ContainsKey($row.Format) -and $hashes[$row.Format] -ne $row.SHA256){throw "Different $($row.Format) output"}
            $hashes[$row.Format]=$row.SHA256
        }
        foreach($format in 'pvrtc1-4','bc1'){
            $samples=@($rows|Where-Object Format -eq $format|Sort-Object {[double]$_.Milliseconds})
            if($samples.Count -ne 5){throw 'Expected five samples'}
            $unit=if($arch -eq 'net10'){"$($samples[2].BytesPerDecode) B/decode"}else{"$($samples[2].Milliseconds) ms/decode"}
            "$key $arch $format $unit"
        }
    }
}
