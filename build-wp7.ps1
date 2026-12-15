param(
    [string]$Flipside = "$PSScriptRoot\..\Flipside",
    [string]$WindEngine = "$PSScriptRoot\..\WindEngine",
    [string]$PhoneRefs = "$PSScriptRoot\out\sdk\refs",
    [switch]$SkipInput
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    function Invoke-Checked([string[]]$Arguments) {
        & dotnet @Arguments
        if ($LASTEXITCODE) { throw "dotnet failed (exit $LASTEXITCODE)" }
    }
    $wp = (Resolve-Path $PhoneRefs).Path
    $out = "$PSScriptRoot\out\wp7"
    $null = New-Item -ItemType Directory -Force $out
    $csc = "$env:ProgramFiles\dotnet\sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
    $base = @($csc,'/nologo','/noconfig','/nostdlib','/unsafe-','/langversion:12','/optimize+','/define:WP7','/target:library')
    foreach ($name in 'mscorlib','System','System.Core','System.Net','System.Xml','System.Xml.Linq') { $base += "/r:$wp\$name.dll" }
    $game = "$Flipside\src\Flipside.Game"
    if (!$SkipInput) {
        Invoke-Checked @('build',"$game\Flipside.Game.csproj",'-c','Release','-p:NuGetAudit=false')
        Invoke-Checked @('build',"$WindEngine\src\WindEngine",'-c','Release','-f','net10.0','-p:NuGetAudit=false')
    }
    Invoke-Checked @('build','src','-c','Release')
    $embedded = @(& ./text-assets.ps1 -WindEngine $WindEngine -Output $out -Profile 'profiles/wind.wp7.json')
    Invoke-Checked ($base+$embedded+@("/out:$out\Legacy.dll")+(Get-ChildItem runtime\*.cs).FullName)
    foreach ($name in 'Microsoft.Xna.Framework','Microsoft.Xna.Framework.Game','Microsoft.Xna.Framework.Input.Touch','Microsoft.Xna.Framework.Graphics','System.Windows') {
        $base += "/r:$wp\$name.dll"
    }
    $base += "/r:$out\Legacy.dll"
    Invoke-Checked ($base+@("/out:$out\Levels.dll",'flipside\Levels.cs'))
    $tool='src\bin\Release\net10.0\ILBackport.dll'
    Invoke-Checked @($tool,"$game\bin\Release\net10.0\Flipside.Game.dll",$out,$wp,$wp,'flipside/wp7.json')
    & ./build-dependencies.ps1 wp7 -WindEngine $WindEngine -PhoneRefs $wp
    Invoke-Checked @($tool,"$WindEngine\src\WindEngine\bin\Release\net10.0\WindEngine.dll",$out,$wp,$wp,"$out/wind-embedded.json")
    & "$WindEngine\src\platforms\Build-Legacy.ps1" -Platform WP7 -Output $out -BuildFonts -PhoneRefs $wp
    Invoke-Checked ($base+@("/out:$out\Flipside.dll","/r:$out\WindEngine.dll","/r:$out\Levels.dll","/r:$out\WindEngine.Platforms.WP7.dll","/r:$out\Flipside.Game.dll",'flipside/Art.cs','flipside/Game.cs','flipside/Phone.cs','flipside/PhonePicture.cs'))
    $stage = "$out\package-$([guid]::NewGuid())"
    $null = New-Item -Type Directory -Path $stage
    Copy-Item "$out\LICENSE.OpenTypeLanguages.txt","$out\StbTrueTypeSharp.md","$out\LICENSE.StbTrueTypeSharp.txt","$out\LICENSE.Unicode.txt","$out\LICENSE.ICU.txt","$out\LICENSE.NLayer.txt","$out\LICENSE.SharpZipLib.txt","$out\StbImageSharp.md","$out\LICENSE.StbImageSharp.txt",'flipside\wp7\*.xml',"$Flipside\assets\audio","$Flipside\assets\levels" -Destination $stage -Recurse
    $manifest = [xml](Get-Content "$stage\AppManifest.xml" -Raw)
    foreach ($part in $manifest.Deployment.'Deployment.Parts'.AssemblyPart) {
        Copy-Item "$out\$($part.Source)" $stage
    }
    Invoke-Checked (@($tool,'verify',$stage,$wp) + @($manifest.Deployment.'Deployment.Parts'.AssemblyPart | ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_.Source) }))
    Invoke-Checked @('run','--project','flipside/baker','-c','Release','--',"$Flipside\assets","$stage\Flipside.content","$Flipside\platforms\app-icon")
    $xap = "$PSScriptRoot\out\Flipside-wp71.xap"
    [IO.Compression.ZipFile]::CreateFromDirectory($stage,"$stage.xap")
    Move-Item -LiteralPath "$stage.xap" -Destination $xap -Force
    Remove-Item -LiteralPath $stage -Recurse
    Get-Item $xap | Select-Object FullName,Length
} finally { Pop-Location }
