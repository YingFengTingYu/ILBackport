param([string]$WindEngine = "$PSScriptRoot\..\WindEngine", [string]$PhoneRefs = "$PSScriptRoot\out\sdk\refs", [switch]$SkipBuild)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    function Invoke-Checked([string[]]$Arguments) {
        & dotnet @Arguments
        if ($LASTEXITCODE) { throw "dotnet failed ($LASTEXITCODE)" }
    }
    if (!$SkipBuild) {
        & ./build.ps1 -WindEngine $WindEngine
        & ./build-wp7.ps1 -WindEngine $WindEngine -PhoneRefs $PhoneRefs -SkipInput
    }
    $wp = (Resolve-Path $PhoneRefs).Path
    $fx = "$env:WINDIR\Microsoft.NET\Framework\v2.0.50727"
    $ref = "$([Environment]::GetFolderPath('ProgramFilesX86'))\Reference Assemblies\Microsoft\Framework\v3.5"
    $wpf = Join-Path (Split-Path $ref) 'v3.0'
    $sdk = "$env:ProgramFiles\dotnet"
    $modern = (Get-ChildItem "$sdk\packs\Microsoft.NETCore.App.Ref\10.*\ref\net10.0" -Directory | Select-Object -Last 1).FullName
    $csc = "$sdk\sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
    $common = @($csc,'/nologo','/noconfig','/nostdlib','/unsafe-','/optimize+','/langversion:12')
    $tool = 'src/bin/Release/net10.0/ILBackport.dll'
    $current = "$PSScriptRoot\out\editor-modern"
    $desktop = "$PSScriptRoot\out\editor35"
    $phone = "$PSScriptRoot\out\editor-wp71"
    $null = New-Item -Type Directory -Force $current,$desktop,$phone
    $fixtures = "$WindEngine\tests\WindEngine.Tests\Fixtures\text"
    $fontNotices = @("$fixtures\Roboto-OFL.txt","$fixtures\NotoComplexScripts-OFL.txt","$WindEngine\licenses\components\Noto\NotoSansCJK-OFL.txt","$WindEngine\licenses\components\Noto\NotoColorEmoji-OFL.txt")
    $notices = @('LICENSE.ICU.txt','LICENSE.Unicode.txt','LICENSE.OpenTypeLanguages.txt','LICENSE.SharpZipLib.txt','LICENSE.StbImageSharp.txt','LICENSE.StbTrueTypeSharp.txt','LICENSE.NLayer.txt','StbImageSharp.md','StbTrueTypeSharp.md')
    $files = @("$fixtures\Roboto-Variable.ttf","$fixtures\NotoSansArabic-Regular.ttf","$WindEngine\assets\fonts\NotoSansCJK-Regular.ttc","$WindEngine\assets\fonts\NotoColorEmoji.ttf")
    foreach ($folder in $current,$desktop,$phone) {
        $null = New-Item -Type Directory -Force "$folder\fonts"
        Copy-Item $files -Destination "$folder\fonts" -Force
        Copy-Item $fontNotices "$folder\fonts" -Force
    }
    # The normal desktop reference uses the engine catalog, including Zstd.
    $replay = "$PSScriptRoot\tests\bin\Release\net10.0"
    Copy-Item "$replay\wind-assets" $current -Recurse -Force
    Copy-Item "$replay\ZstdSharp.dll","$WindEngine\src\WindEngine\bin\Release\net10.0\WindEngine.dll" $current -Force
    $deps = Get-Content "$WindEngine\src\WindEngine\obj\project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
    foreach ($package in 'StbTrueTypeSharp','StbImageSharp') {
        $key = $deps.targets['net10.0'].Keys | Where-Object { $_ -like "$package/*" }
        $lib = $deps.targets['net10.0'][$key].runtime.Keys | Select-Object -First 1
        $source = $deps.packageFolders.Keys | ForEach-Object { Join-Path $_ $deps.libraries[$key].path $lib } |
            Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        Copy-Item $source $current -Force
    }
    $flags = $common + @("/r:$current\WindEngine.dll","/r:$modern\System.Runtime.dll","/r:$modern\System.Collections.dll","/r:$modern\System.Console.dll","/r:$modern\System.Numerics.Vectors.dll")
    $demo = 'WindEngine.FontSmoke'
    Invoke-Checked ($flags + @('/target:library',"/out:$current\$demo.dll",'editor/Editor.cs'))
    Invoke-Checked ($flags + @("/r:$current\$demo.dll","/out:$current\Probe.dll",'editor/Probe.cs','editor/Assets.cs'))
    '{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}' | Set-Content "$current\Probe.runtimeconfig.json"

    $manifest = [xml](Get-Content editor/AppManifest.xml -Raw)
    $parts = @($manifest.Deployment.'Deployment.Parts'.AssemblyPart | ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_.Source) })
    foreach ($target in 'net35','wp7') {
        $isPhone = $target -eq 'wp7'
        if ($isPhone) {
            $from = 'out/wp7'
            $folder = $phone
            $core = $refs = $wp
        } else {
            $from = 'out/win35'
            $folder = $desktop
            $core = $fx
            $refs = $ref
        }
        foreach ($name in $parts) {
            if ($name -notin 'WindEditor','EditorAssets',$demo,'WindEngine.Platforms.WP7') {
                Copy-Item "$from\$name.dll" $folder -Force
            }
        }
        foreach ($notice in $notices) { Copy-Item "$from\$notice" $folder -Force }
        $profile = Get-Content "profiles/$target.json" -Raw | ConvertFrom-Json -AsHashtable
        $profile.CompatibleOnly = $false
        $profile.References = @('WindEngine','StbTrueTypeSharp','ILBackport.Outlines')
        $config = "$current\$target.json"
        $profile | ConvertTo-Json -Depth 8 | Set-Content $config
        Invoke-Checked @($tool,"$current\$demo.dll",$folder,$core,$refs,$config)
        $flags = $common + @("/r:$core\mscorlib.dll","/r:$core\System.dll","/r:$refs\System.Core.dll")
        if ($isPhone) {
            $flags += @('/define:WP7',"/r:$wp\Microsoft.Xna.Framework.dll","/r:$wp\Microsoft.Xna.Framework.Game.dll")
        }
        Invoke-Checked ($flags + @('/target:library',"/out:$folder\EditorAssets.dll",'editor/Assets.cs'))
        $flags += @("/r:$folder\EditorAssets.dll","/r:$folder\$demo.dll","/r:$folder\WindEngine.dll","/r:$folder\Legacy.dll")
        if ($isPhone) {
            Copy-Item "$from\WindEngine.Platforms.WP7.dll",'editor\*.xml' $folder -Force
            Invoke-Checked ($flags + @('/target:library',"/r:$folder\WindEngine.Platforms.WP7.dll","/out:$folder\WindEditor.dll",'editor/Phone.cs'))
        } else {
            Copy-Item "$from\WindEngine.Platforms.WinForms.dll","$from\SharpDX*.dll","$from\SharpDX.License.txt" $folder -Force
            Invoke-Checked ($flags + @('/target:winexe',"/r:$fx\System.Drawing.dll","/r:$fx\System.Windows.Forms.dll","/r:$wpf\WindowsBase.dll","/r:$wpf\PresentationCore.dll","/r:$folder\WindEngine.Platforms.WinForms.dll","/out:$folder\WindEditor.exe",'editor/Window.cs'))
        }
    }
    Invoke-Checked (@($tool,'verify',$phone,$wp) + $parts)
    Add-Type -AssemblyName System.Drawing
    foreach ($size in 62,173) {
        $path = if ($size -eq 62) { 'Icon.png' } else { 'Background.png' }
        $image = [Drawing.Bitmap]::new($size,$size)
        $g = [Drawing.Graphics]::FromImage($image)
        $pen = [Drawing.Pen]::new([Drawing.Color]::FromArgb(122,235,205),$size / 12)
        try {
            $g.Clear([Drawing.Color]::FromArgb(12,23,37))
            $g.SmoothingMode = 'AntiAlias'
            $g.ScaleTransform($size/100.0,$size/100.0)
            $pen.Width = 7
            $g.DrawLines($pen,[Drawing.Point[]]@([Drawing.Point]::new(16,26),[Drawing.Point]::new(33,74),[Drawing.Point]::new(50,38),[Drawing.Point]::new(67,74),[Drawing.Point]::new(84,26)))
            $image.Save("$phone\$path",[Drawing.Imaging.ImageFormat]::Png)
        } finally { $pen.Dispose(); $g.Dispose(); $image.Dispose() }
    }
    $xap = "$PSScriptRoot\out\WindEditor-wp71.xap"
    $temp = "$xap.tmp-$([guid]::NewGuid())"
    $archive = [IO.Compression.ZipFile]::Open($temp,'Create')
    try {
        $entries = @('AppManifest.xml','WMAppManifest.xml','Icon.png','Background.png') + $notices
        $entries += @($parts | ForEach-Object { "$_.dll" })
        $entries += @(($files + $fontNotices) | ForEach-Object { 'fonts/' + [IO.Path]::GetFileName($_) })
        foreach ($relative in $entries) {
            $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,"$phone\$relative",$relative)
        }
    } finally { $archive.Dispose() }
    Move-Item -LiteralPath $temp -Destination $xap -Force
    Get-Item "$desktop\WindEditor.exe",$xap | Select-Object FullName,Length
} finally { Pop-Location }
