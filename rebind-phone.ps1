param([string]$Out, [string[]]$Assemblies, [string]$Cecil="$PSScriptRoot/src/bin/Release/net10.0/Mono.Cecil.dll")
# Rebind only disposable copies extracted from a verified WP7.1 package.
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Add-Type -Path (Resolve-Path $Cecil)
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
foreach ($name in $Assemblies) {
    $file = "$out\$name.dll"
    $resolver = [Mono.Cecil.DefaultAssemblyResolver]::new()
    $resolver.AddSearchDirectory((Resolve-Path $out).Path)
    $reader = [Mono.Cecil.ReaderParameters]::new()
    $reader.AssemblyResolver = $resolver
    $m = [Mono.Cecil.ModuleDefinition]::ReadModule([IO.MemoryStream]::new([IO.File]::ReadAllBytes($file)), $reader)
    try {
        if (($m.AssemblyReferences | Where-Object Name -eq mscorlib).Version.ToString() -ne '2.0.5.0') { throw "Expected WP7 core in $name" }
        foreach ($t in $m.GetTypes()) { foreach ($method in $t.Methods) { $null = $method.Body } }
        $refs = @{}
        foreach ($id in @($m.AssemblyReferences)) {
            if ($id.Name -eq 'Legacy') { $refs.Legacy = $id }
            if ($names.ContainsKey($id.Name)) {
                $id.Version = $names[$id.Name].Version
                $id.PublicKeyToken = $names[$id.Name].PublicKeyToken
                $refs[$id.Name] = $id
            } elseif ($id.Name -eq 'Microsoft.Xna.Framework') {
                $null = $m.AssemblyReferences.Remove($id)
            }
        }
        # The phone C# compiler also emits this lock overload in libraries
        # compiled directly for the SDK. CLR 2 has only Enter(object).
        if ($name -eq 'Legacy' -or $refs.ContainsKey('Legacy')) {
            $enter = if ($name -eq 'Legacy') {
                $m.GetType('ILBackport.Library').Methods | Where-Object Name -eq Enter
            } else {
                $library = [Mono.Cecil.TypeReference]::new('ILBackport','Library',$m,$refs.Legacy)
                $methodRef = [Mono.Cecil.MethodReference]::new('Enter',$m.TypeSystem.Void,$library)
                $methodRef.Parameters.Add([Mono.Cecil.ParameterDefinition]::new($m.TypeSystem.Object))
                $methodRef.Parameters.Add([Mono.Cecil.ParameterDefinition]::new([Mono.Cecil.ByReferenceType]::new($m.TypeSystem.Boolean)))
                $methodRef
            }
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
        }
        # WP7 has the enumeration form of the DTD setting. CLR 2 only has the boolean form.
        if ($name -eq 'Legacy') {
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
    } finally { $m.Dispose(); $resolver.Dispose() }
}
