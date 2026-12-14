param([string]$WindEngine = "$PSScriptRoot\..\WindEngine", [string]$Flipside = "$PSScriptRoot\..\Flipside", [string]$PhoneRefs = "$PSScriptRoot\out\sdk\refs")
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    # Load our XAP, without modifying either the package or the unbound phone output.
    Add-Type -Path (Resolve-Path src/bin/Release/net10.0/Mono.Cecil.dll)
    $out = "$PSScriptRoot\out\phone-test-$([Guid]::NewGuid())"
    [IO.Compression.ZipFile]::ExtractToDirectory("$PSScriptRoot\out\Flipside-wp71.xap",$out)
    $packed = @(Get-ChildItem "$out\sprites" -File -Filter '*.png' | Get-FileHash | Select-Object -ExpandProperty Hash | Sort-Object)
    $source = @(Get-ChildItem "$Flipside\assets\images" -File -Recurse -Filter '*.png' | Get-FileHash | Select-Object -ExpandProperty Hash | Sort-Object)
    if ($packed.Count -eq 0 -or (Compare-Object $packed $source)) { throw 'Packaged sprites differ from input PNGs' }
    Write-Host "PASS $($packed.Count) original PNGs in the XAP"
    $fx = "$env:WINDIR\Microsoft.NET\Framework\v2.0.50727"
    $ref = "$([Environment]::GetFolderPath('ProgramFilesX86'))\Reference Assemblies\Microsoft\Framework\v3.5"
    $owners = @{}
    $names = @{}
    $classic = @("$fx\mscorlib.dll","$fx\System.dll","$ref\System.Core.dll","$fx\System.Xml.dll","$ref\System.Xml.Linq.dll")
    foreach ($file in $classic) {
        $m = [Mono.Cecil.ModuleDefinition]::ReadModule($file)
        $id = $m.Assembly.Name
        $names[$id.Name] = $id
        foreach ($t in $m.Types) { if ($t.IsPublic) { $owners[$t.FullName] = $id.Name } }
        $m.Dispose()
    }
    # Keep the synthetic pointer fixture out of the XAP. Lower it against the same
    # Legacy.dll before changing any framework scopes.
    $csc = "$env:ProgramFiles\dotnet\sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
    $modern = (Get-ChildItem "$env:ProgramFiles\dotnet\packs\Microsoft.NETCore.App.Ref\10.*\ref\net10.0" -Directory | Select-Object -Last 1).FullName
    $null = New-Item -ItemType Directory -Force "$out\source"
    dotnet $csc /nologo /noconfig /nostdlib /unsafe+ /optimize+ /target:library "/r:$modern\System.Runtime.dll" "/r:$modern\System.Runtime.InteropServices.dll" "/out:$out\source\Pointer.dll" tests/protocol/Pointer.cs
    if ($LASTEXITCODE) { throw "Pointer fixture build failed" }
    dotnet src/bin/Release/net10.0/ILBackport.dll "$out\source\Pointer.dll" $out $PhoneRefs $PhoneRefs wp7
    if ($LASTEXITCODE) { throw "Phone pointer conversion failed" }
    foreach ($name in 'Legacy','Levels','NLayer','ICSharpCode.SharpZipLib','StbImageSharp','ILBackport.Png','ILBackport.Outlines','StbTrueTypeSharp','WindEngine.Fonts.Legacy','WindEngine','Flipside.Game','Pointer') {
        $file = "$out\$name.dll"
        $m = [Mono.Cecil.ModuleDefinition]::ReadModule([IO.MemoryStream]::new([IO.File]::ReadAllBytes($file)))
        try {
            if (($m.AssemblyReferences | Where-Object Name -eq mscorlib).Version.ToString() -ne '2.0.5.0') { throw "Expected WP7 core in $name" }
            foreach ($t in $m.GetTypes()) { foreach ($method in $t.Methods) { $null = $method.Body } }
            $refs = @{}
            foreach ($id in @($m.AssemblyReferences)) {
                if ($names.ContainsKey($id.Name)) {
                    $id.Version = $names[$id.Name].Version
                    $id.PublicKeyToken = $names[$id.Name].PublicKeyToken
                    $refs[$id.Name] = $id
                } elseif ($id.Name -eq 'Microsoft.Xna.Framework') {
                    $null = $m.AssemblyReferences.Remove($id)
                }
            }
            # WP7 has the enumeration form of the DTD setting. CLR 2 only has the boolean form.
            if ($name -eq 'Legacy') {
                # The phone C# compiler uses the two-argument lock overload,
                # including in Legacy itself. Desktop CLR 2 lacks it.
                $enter = $m.GetType('ILBackport.Library').Methods | Where-Object Name -eq Enter
                foreach ($type in $m.GetTypes()) {
                    foreach ($method in $type.Methods) {
                        if (!$method.HasBody) { continue }
                        foreach ($instruction in $method.Body.Instructions) {
                            if ($instruction.Operand -is [Mono.Cecil.MethodReference] -and
                                $instruction.Operand.FullName -eq 'System.Void System.Threading.Monitor::Enter(System.Object,System.Boolean&)') {
                                $instruction.Operand = $enter
                            }
                        }
                    }
                }
                foreach ($method in $m.GetType('ILBackport.Library').Methods) {
                    if ($method.Name -ne 'Load') { continue }
                    foreach ($instruction in $method.Body.Instructions) {
                        if ($instruction.Operand -is [Mono.Cecil.MethodReference] -and $instruction.Operand.Name -eq 'set_DtdProcessing') {
                            if ($instruction.Previous.OpCode.Code -ne 'Ldc_I4_0') { throw 'Unexpected DTD mode' }
                            $instruction.Previous.OpCode = [Mono.Cecil.Cil.OpCodes]::Ldc_I4_1
                            $instruction.Operand.Name = 'set_ProhibitDtd'
                            $instruction.Operand.Parameters[0].ParameterType = $m.TypeSystem.Boolean
                        }
                    }
                }
            }
            foreach ($member in $m.GetMemberReferences()) {
                if ($member.DeclaringType.FullName -eq 'Microsoft.Xna.Framework.TitleContainer' -and $member.Name -eq 'OpenStream') {
                    $member.Name = 'OpenRead'
                    $member.ReturnType = [Mono.Cecil.TypeReference]::new('System.IO','FileStream',$m,$refs.mscorlib)
                }
            }
            foreach ($t in $m.GetTypeReferences()) {
                if ($t.FullName -eq 'Microsoft.Xna.Framework.TitleContainer') { $t.Name = 'File'; $t.Namespace = 'System.IO' }
                if ($t.DeclaringType -or $t.Scope.Name -eq 'Legacy') { continue }
                $owner = $owners[$t.FullName]
                if (!$owner) { continue }
                if (!$refs.ContainsKey($owner)) {
                    $refs[$owner] = [Mono.Cecil.AssemblyNameReference]::Parse($names[$owner].FullName)
                    $m.AssemblyReferences.Add($refs[$owner])
                }
                $t.Scope = $refs[$owner]
            }
            $m.Write($file)
        } finally { $m.Dispose() }
    }
    & "$WindEngine\src\platforms\Build-Legacy.ps1" -Platform WinForms -Output $out
    $wpf = Join-Path (Split-Path $ref) 'v3.0'
    $base = @($csc,'/nologo','/noconfig','/nostdlib','/unsafe-','/langversion:12','/optimize+','/define:PHONE_RESOURCES')
    $base += @($classic | ForEach-Object { "/r:$_" })
    foreach ($name in 'Legacy','Levels','NLayer','ICSharpCode.SharpZipLib','StbImageSharp','ILBackport.Png','WindEngine','Flipside.Game','WindEngine.Platforms.WinForms') { $base += "/r:$out\$name.dll" }
    dotnet @base /target:exe "/out:$out\RunPointer.exe" "/r:$out\Pointer.dll" tests/protocol/RunPointer.cs
    if ($LASTEXITCODE) { throw "Phone pointer probe build failed" }
    & "$out\RunPointer.exe"
    if ($LASTEXITCODE) { throw "Phone pointer probe failed" }
    dotnet @base /target:exe "/out:$out\Replay.exe" tests/Replay.cs
    if ($LASTEXITCODE) { throw "Replay build failed" }
    dotnet @base "/r:$fx\System.Drawing.dll" "/r:$fx\System.Windows.Forms.dll" "/r:$wpf\WindowsBase.dll" "/r:$wpf\PresentationCore.dll" /target:winexe "/out:$out\PhoneTest.exe" flipside/Art.cs flipside/PhonePicture.cs flipside/Game.cs flipside/Window.cs
    if ($LASTEXITCODE) { throw "Host build failed" }
    & "$PSScriptRoot\test-engine.ps1" -WindEngine $WindEngine -Flipside $Flipside -Output $out
    & "$PSScriptRoot\test-fonts.ps1" -WindEngine $WindEngine -Output $out
    $pv = Get-ChildItem "$([Environment]::GetFolderPath('ProgramFilesX86'))\Microsoft SDKs\Windows" -Recurse -Filter PEVerify.exe -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1
    if ($pv) {
        foreach ($file in 'Pointer.dll','WindEngine.dll','ICSharpCode.SharpZipLib.dll','StbImageSharp.dll','ILBackport.Png.dll','ILBackport.Outlines.dll','StbTrueTypeSharp.dll','WindEngine.Fonts.Legacy.dll','Fonts.exe','NLayer.dll','Legacy.dll','Flipside.Game.dll','Levels.dll') {
            & $pv.FullName "$out\$file" /nologo
            if ($LASTEXITCODE) { throw "PEVerify failed on rebound $file" }
        }
    }
    $test = Start-Process -FilePath "$out\PhoneTest.exe" -WorkingDirectory $out -ArgumentList '--smoke smoke' -WindowStyle Hidden -PassThru
    if (!$test.WaitForExit(60000)) { $test.Kill(); throw 'Phone asset test timed out' }
    if ($test.ExitCode) { throw (Get-Content "$out\smoke\error.txt" -Raw) }
    Get-Content "$out\smoke\window.txt"
    foreach ($image in Get-ChildItem "$out\smoke\*.png") {
        if ((Get-FileHash $image.FullName).Hash -ne (Get-FileHash "out\smoke\$($image.Name)").Hash) { throw "Frame mismatch $image" }
    }
    Push-Location $out
    try {
        & .\Replay.exe 300 15 > tracks.txt
        if ($LASTEXITCODE) { throw 'Phone IL test failed' }
    } finally { Pop-Location }
    dotnet tests\bin\Release\net10.0\Replay.dll 300 15 > "$out\modern.txt"
    if ($LASTEXITCODE -or (Get-FileHash "$out\tracks.txt").Hash -ne (Get-FileHash "$out\modern.txt").Hash) { throw 'Phone logic diverged' }
    Write-Host 'PASS WP7 IL rebound to CLR 2, 4800 frames and all captured frames match.'
} finally { Pop-Location }
