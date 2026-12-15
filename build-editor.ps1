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
    $pack = "$PSScriptRoot\out\editor-pack-$([guid]::NewGuid())"
    & ./editor/pack.ps1 -WindEngine $WindEngine -Output $pack
    $assets = @(Get-ChildItem "$pack\wind-assets" -File)
    # Preserve old build results outside the app if upgrading from loose fonts
    # or when a content-addressed bundle name changes.
    $outRoot = (Resolve-Path "$PSScriptRoot\out").Path
    foreach ($folder in $current,$desktop,$phone) {
        $previous = @(Get-ChildItem "$folder\wind-assets" -File -ErrorAction SilentlyContinue)
        if ((Test-Path "$folder\fonts") -or @($previous | Where-Object Name -NotIn $assets.Name).Count) {
            $old = (Resolve-Path -LiteralPath $folder).Path
            if ((Split-Path $old) -ne $outRoot) { throw "Unexpected build directory: $old" }
            Move-Item -LiteralPath $old -Destination "$old.previous-$([guid]::NewGuid())"
        }
        $null = New-Item -Type Directory -Force "$folder\wind-assets","$folder\licenses"
        Copy-Item -LiteralPath $assets.FullName -Destination "$folder\wind-assets" -Force
    }
    $fixtures = "$WindEngine\tests\WindEngine.Tests\Fixtures\text"
    $fontNotices = @("$fixtures\Roboto-OFL.txt","$fixtures\NotoComplexScripts-OFL.txt","$WindEngine\licenses\components\Noto\NotoSansCJK-OFL.txt","$WindEngine\licenses\components\Noto\NotoColorEmoji-OFL.txt","$WindEngine\licenses\components\Unifont\OFL-1.1.txt")
    $notices = @('LICENSE.ICU.txt','LICENSE.Unicode.txt','LICENSE.OpenTypeLanguages.txt','LICENSE.SharpZipLib.txt','LICENSE.StbImageSharp.txt','LICENSE.StbTrueTypeSharp.txt','LICENSE.NLayer.txt','StbImageSharp.md','StbTrueTypeSharp.md')
    foreach ($folder in $current,$desktop,$phone) {
        Copy-Item $fontNotices "$folder\licenses" -Force
    }
    # The normal desktop reference uses the engine catalog, including Zstd.
    $replay = "$PSScriptRoot\tests\bin\Release\net10.0"
    Copy-Item "$replay\ZstdSharp.dll","$WindEngine\src\WindEngine\bin\Release\net10.0\WindEngine.dll" $current -Force
    $deps = Get-Content "$WindEngine\src\WindEngine\obj\project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
    foreach ($package in 'StbTrueTypeSharp','StbImageSharp') {
        $key = $deps.targets['net10.0'].Keys | Where-Object { $_ -like "$package/*" }
        $lib = $deps.targets['net10.0'][$key].runtime.Keys | Select-Object -First 1
        $source = $deps.packageFolders.Keys | ForEach-Object { Join-Path $_ $deps.libraries[$key].path $lib } |
            Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        Copy-Item $source $current -Force
    }
    $flags = $common + @("/r:$current\WindEngine.dll","/r:$modern\System.Runtime.dll","/r:$modern\System.Collections.dll","/r:$modern\System.Console.dll","/r:$modern\System.Numerics.Vectors.dll","/r:$modern\System.Memory.dll","/r:$modern\System.Threading.dll","/r:$modern\System.Threading.Thread.dll","/r:$modern\System.Security.Cryptography.dll")
    $demo = 'WindEngine.FontSmoke'
    Invoke-Checked ($flags + @('/target:library',"/out:$current\$demo.dll",'editor/Editor.cs'))
    Invoke-Checked ($flags + @("/r:$current\$demo.dll","/out:$current\Probe.dll",'editor/Probe.cs','editor/ResourceAudit.cs','editor/Assets.cs'))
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
            if ($name -notin 'WindEditor','EditorAssets','WindEngine','Legacy',$demo,'WindEngine.Platforms.WP7') {
                Copy-Item "$from\$name.dll" $folder -Force
            }
        }
        foreach ($notice in $notices) { Copy-Item "$from\$notice" $folder -Force }
        # Build a plain runtime. No embedded data, no standalone text redirects.
        $runtime = $common + @('/target:library',"/out:$folder\Legacy.dll","/r:$core\mscorlib.dll","/r:$core\System.dll","/r:$refs\System.Core.dll","/r:$core\System.Xml.dll","/r:$refs\System.Xml.Linq.dll")
        if ($isPhone) { $runtime += @('/define:WP7',"/r:$core\System.Net.dll") }
        Invoke-Checked ($runtime + (Get-ChildItem runtime\*.cs).FullName)
        Invoke-Checked @($tool,"$current\WindEngine.dll",$folder,$core,$refs,"profiles/wind.$target.json")
        $profile = Get-Content "profiles/$target.json" -Raw | ConvertFrom-Json -AsHashtable
        $profile.CompatibleOnly = $false
        $profile.References = @('WindEngine','StbTrueTypeSharp','ILBackport.Outlines','ILBackport.Zstd')
        $config = "$current\$target.json"
        $profile | ConvertTo-Json -Depth 8 | Set-Content $config
        Invoke-Checked @($tool,"$current\$demo.dll",$folder,$core,$refs,$config)
        $flags = $common + @("/r:$core\mscorlib.dll","/r:$core\System.dll","/r:$refs\System.Core.dll")
        if ($isPhone) {
            $flags += @('/define:WP7',"/r:$wp\Microsoft.Xna.Framework.dll","/r:$wp\Microsoft.Xna.Framework.Game.dll")
        }
        $flags += @("/r:$folder\$demo.dll","/r:$folder\WindEngine.dll","/r:$folder\Legacy.dll")
        Invoke-Checked ($flags + @('/define:LEGACY','/target:library',"/out:$folder\EditorAssets.dll",'editor/Assets.cs','ports/FontStyle/FontStyleReader.cs'))
        if ($isPhone) { $contentFlags = $flags }
        $flags += "/r:$folder\EditorAssets.dll"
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
    function Write-EditorXap([string]$folder, [string]$xap, [string[]]$dataFiles) {
        $temp = "$xap.tmp-$([guid]::NewGuid())"
        $archive = [IO.Compression.ZipFile]::Open($temp,'Create')
        try {
            $entries = @('AppManifest.xml','WMAppManifest.xml','Icon.png','Background.png') + $notices
            $entries += @($parts | ForEach-Object { "$_.dll" })
            $entries += @($fontNotices | ForEach-Object { 'licenses/' + [IO.Path]::GetFileName($_) })
            foreach ($relative in ($entries + $dataFiles)) {
                $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,"$folder\$relative",$relative)
            }
        } finally { $archive.Dispose() }
        Move-Item -LiteralPath $temp -Destination $xap -Force
        Get-Item $xap | Select-Object FullName,Length
    }
    Write-EditorXap $phone "$PSScriptRoot\out\WindEditor-wp71.xap" @($assets | ForEach-Object { 'wind-assets/' + $_.Name })

    # The same WindPack output also exercises the optional portable container.
    # Publish once with the modern tool. No directory fallback in these apps.
    Invoke-Checked @("$WindEngine\tools\WindEngine.Pack\bin\Release\net10.0\WindEngine.Pack.dll",'content',"$pack\wind-assets","$pack\Game.content",'full')
    foreach ($folder in $current,$desktop,$phone) {
        $copy = Join-Path $outRoot ((Split-Path $folder -Leaf) -replace '^editor','editor-content')
        $null = New-Item -Type Directory -Path $copy -Force
        if (Test-Path "$copy\wind-assets") { throw "Unexpected wind-assets in archive app $copy" }
        Copy-Item "$pack\Game.content","$folder\*.dll","$folder\licenses","$folder\*.txt","$folder\*.md" $copy -Recurse -Force
        if ($folder -eq $current) {
            Copy-Item "$folder\Probe.runtimeconfig.json" $copy -Force
        } elseif ($folder -eq $desktop) {
            Copy-Item "$folder\WindEditor.exe" $copy -Force
            Get-Item "$folder\WindEditor.exe","$copy\WindEditor.exe" | Select-Object FullName,Length
        } else {
            Copy-Item "$folder\*.xml","$folder\*.png" $copy -Force
            Invoke-Checked ($contentFlags + @('/define:LEGACY,CONTENT','/target:library',"/out:$copy\EditorAssets.dll",'editor/Assets.cs','ports/FontStyle/FontStyleReader.cs'))
            Invoke-Checked (@($tool,'verify',$copy,$wp) + $parts)
            Write-EditorXap $copy "$PSScriptRoot\out\WindEditor-content-wp71.xap" @('Game.content')
        }
    }
} finally { Pop-Location }
