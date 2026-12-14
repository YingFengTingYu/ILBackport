param([string]$Flipside = "$PSScriptRoot\..\Flipside", [switch]$SkipInput,[string]$WindEngine = "$PSScriptRoot\..\WindEngine")
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    $out = Join-Path $PSScriptRoot 'out\win35'
    $fx = "$env:WINDIR\Microsoft.NET\Framework\v2.0.50727"
    $ref = "$([Environment]::GetFolderPath('ProgramFilesX86'))\Reference Assemblies\Microsoft\Framework\v3.5"
    $csc = "$env:ProgramFiles\dotnet\sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
    $common=@('/nologo','/noconfig','/nostdlib','/unsafe-','/optimize+','/langversion:12',"/r:$fx\mscorlib.dll","/r:$fx\System.dll","/r:$ref\System.Core.dll","/r:$fx\System.Xml.dll","/r:$ref\System.Xml.Linq.dll")
    function Invoke-Checked([string[]]$Arguments) {
        & dotnet @Arguments
        if ($LASTEXITCODE) { throw "dotnet failed (exit $LASTEXITCODE)" }
    }
    New-Item -Type Directory -Path $out -Force | Out-Null
    $game=Join-Path $Flipside 'src\Flipside.Game'
    $inputDir=Join-Path $game 'bin\Release\net10.0'
    if (!$SkipInput) {
        Invoke-Checked @('build',"$game\Flipside.Game.csproj",'-c','Release','-p:NuGetAudit=false')
    }
    $embedded = @(& ./text-assets.ps1 -WindEngine $WindEngine -Output $out -Profile 'profiles/wind.net35.json')
    Invoke-Checked (@($csc)+$common+$embedded+@('/target:library',"/out:$out\Legacy.dll")+(Get-ChildItem runtime\*.cs).FullName)
    Invoke-Checked (@($csc)+$common+@('/target:library',"/out:$out\Levels.dll","/r:$out\Legacy.dll",'flipside\Levels.cs'))
    Invoke-Checked @('build','src','-c','Release')
    $tool='src\bin\Release\net10.0\ILBackport.dll'
    Invoke-Checked @($tool, "$inputDir\Flipside.Game.dll", $out,$fx,$ref,'flipside/net35.json')
    $engineVersion=((Get-Content "$game\obj\project.assets.json" -Raw | ConvertFrom-Json -AsHashtable).libraries.Keys |
        Where-Object { $_ -like 'WindEngine/*' } | Select-Object -First 1).Split('/')[1]
    $wind="$WindEngine\src\WindEngine\bin\Release\net10.0\WindEngine.dll"
    if (!$SkipInput) { Invoke-Checked @('build',"$WindEngine\src\WindEngine",'-c','Release','-f','net10.0','-p:NuGetAudit=false') }
    & ./build-dependencies.ps1 net35 -WindEngine $WindEngine
    Invoke-Checked @($tool,$wind,$out,$fx,$ref,"$out/wind-embedded.json")
    & "$WindEngine\src\platforms\Build-Legacy.ps1" -Platform WinForms -Output $out -BuildFonts
    Copy-Item "$Flipside\assets\levels" -Destination $out -Recurse -Force
    $playerRefs=@("/r:$out\Legacy.dll","/r:$out\Levels.dll","/r:$out\Flipside.Game.dll","/r:$out\WindEngine.dll")
    Invoke-Checked (@($csc)+$common+$playerRefs+@('/target:exe',"/out:$out\Replay.exe",'tests\Replay.cs'))
    Invoke-Checked @('run','--project','flipside/baker','-c','Release','--',"$Flipside\assets","$out\Flipside.content")
    Copy-Item "$Flipside\assets\audio" -Destination $out -Recurse -Force
    $wpf = Join-Path (Split-Path $ref) 'v3.0'
    $desktop=@("/r:$out\WindEngine.Platforms.WinForms.dll","/r:$fx\System.Drawing.dll","/r:$fx\System.Windows.Forms.dll","/r:$wpf\WindowsBase.dll","/r:$wpf\PresentationCore.dll")
    Invoke-Checked (@($csc)+$common+$playerRefs+$desktop+@('/target:winexe',"/out:$out\Flipside.exe",'flipside\Art.cs','flipside\Game.cs','flipside\Window.cs','flipside\WindowTrace.cs'))
    $files='WindEngine.Fonts.Legacy.dll','ILBackport.Zstd.dll','ILBackport.Outlines.dll','LICENSE.OpenTypeLanguages.txt','StbTrueTypeSharp.dll','LICENSE.StbTrueTypeSharp.txt','StbTrueTypeSharp.md','LICENSE.Unicode.txt','LICENSE.ICU.txt','ICSharpCode.SharpZipLib.dll','StbImageSharp.dll','ILBackport.Png.dll','LICENSE.SharpZipLib.txt','StbImageSharp.md','LICENSE.StbImageSharp.txt','NLayer.dll','LICENSE.NLayer.txt','SharpDX.License.txt','SharpDX.dll','SharpDX.Direct3D9.dll','WindEngine.Platforms.WinForms.dll','Flipside.exe','Flipside.Game.dll','Legacy.dll','Levels.dll','WindEngine.dll','Flipside.content','levels','audio'
    Compress-Archive -LiteralPath ($files | ForEach-Object { Join-Path $out $_ }) -DestinationPath "$PSScriptRoot\out\Flipside-net35.zip" -Force
    Invoke-Checked @('build','tests\Replay.csproj','-c','Release','--configfile',"$Flipside\NuGet.Config","-p:GameDir=$inputDir","-p:EngineVersion=$engineVersion")
} finally { Pop-Location }
