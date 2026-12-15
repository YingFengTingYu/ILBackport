# 从源码运行转换器

从仓库根目录用 PowerShell 7 运行。需要 Windows 和 .NET 10 SDK。`net35` 需要 CLR 2 和 3.5 引用程序集，`wp7` 需要手机 SDK 引用程序集，`netstandard2.0` 使用 NuGet 还原的目标引用和 System.Memory，`netstandard2.1` 使用 SDK 中的 NETStandard.Library.Ref 2.1 和框架内置的 Span。两版 Standard 目标使用源码工具。

## 单个程序集

```powershell
.\convert.ps1 .\Example.dll .\out\example35 net35
.\convert.ps1 .\Example.dll .\out\example71 wp7 -PhoneRefs .\out\sdk\refs
.\convert.ps1 .\Example.dll .\out\example20 netstandard2.0
.\convert.ps1 .\Example.dll .\out\example21 netstandard2.1
.\convert.ps1 .\Example.dll .\out\safe35 net35 -AllowUnsafe:$false
```

命令构建编译器和相应的 `Legacy.dll`。先转换依赖，再通过 `-Reference` 传入已转换的 DLL 或为目标平台编写的适配 DLL。每种目标请使用独立的输出目录，避免覆盖其他目标的运行库。可以用 `-TypeMap @{ 'Source.Type' = 'Target.Type' }` 增补映射，用 `-Include` 指定入口类型并保留其静态依赖闭包，用 `-Exclude` 删除由适配器接管的类型。`-DropResources` 可显式去掉程序集资源。

用 `-RedirectCalls` 将静态调用重定向到 `Legacy.dll` 或 `-Reference` 中的公开静态方法。键和值都是完成类型映射后的 Cecil 方法签名，包含返回类型和参数类型。转换器检查参数和返回值的程序集身份，保留泛型方法的实参，拒绝目标不唯一、签名不匹配、带额外泛型约束或未命中的配置。方法定义和其他重载保持原样。`-OmitMembers` 接受类型名到成员列表的映射。例如，协议测试使用以下配置。

```powershell
$redirect = @{
    'System.Int32 Probe::Pick(System.Int32,System.Int32,System.Int32)' = 'System.Int32 ILBackport.Library::Clamp(System.Int32,System.Int32,System.Int32)'
}
.\convert.ps1 .\out\protocol\source\Probe.dll .\out\example35 net35 -RedirectCalls $redirect -OmitMembers @{ Probe = @('Excluded') }
```

默认严格模式会在有不兼容项时返回失败，输出 `*.dll.report.json`，不写本次 DLL。已存在的旧文件不代表本次成功。`-CompatibleOnly` 才会输出通过静态检查及传递依赖检查的类型组。每个顶层类型和它的嵌套类型视为一组，计数包含 `<Module>` 和编译器生成类型。报告列出可保留类型、直接阻塞的成员或指令，以及依赖了阻塞类型的其他类型。静态检查无法覆盖反射查找、运行时布局和程序语义。

若直接调用 `dotnet src/bin/Release/net10.0/ILBackport.dll`，五个参数依次为输入 DLL、已有目标运行库的输出目录、目标核心库目录、扩展引用目录和配置 JSON 或目标名。 `profiles/<目标>.json` 是 `convert.ps1` 的基础配置。`verify` 子命令接受包含目标 DLL 的目录、手机引用目录和不带扩展名的程序集名列表。

## CLR 2 的可选依赖

在 JSON 的 `FrameworkReferences` 中列出 `System.Drawing` 或 `System.Windows.Forms` 时，工具从 CLR 2 目录解析对应程序集。MSBuild 同时跟踪所用文件的内容哈希。XML 转换仅接受直接设置常量 `DtdProcessing.Prohibit` 的调用，改写为 `ProhibitDtd = true`。其他模式和动态参数仍会报错。

包内的 `tools/net35/ILBackport.Zstd.dll` 供原生 Span 模式按需使用。它支持有界、无字典的单帧解压。把该文件列入 `ILBackportSupport`，在配置的 `References` 中加入 `ILBackport.Zstd`，按需要把源类型映射到 `ILBackport.Compression.Decompressor`。转换器仍会逐个检查调用签名。默认项目不复制该文件。

## 指针策略

`net35`、`netstandard2.0` 和 `netstandard2.1` 默认保留受支持的 unsafe IL。可使用 PowerShell 参数 `-AllowUnsafe:$false`、JSON 属性 `"AllowUnsafe": false` 或在五个 CLI 参数后追加 `--allow-unsafe=false`。使用 MSBuild 时用 `ILBackportAllowUnsafe` 控制，项目属性优先于配置文件。报告字段 `AllowUnsafe` 记录实际生效的模式。

- `wp7`、`ArrayBuffers`、`PointerSubset`、`FixedCalls` 和 `AddressImports` 等显式托管地址规则默认选用托管转换，强制开启 unsafe 会失败。`DesktopInterop` 只在开启 unsafe 的 net35 上可用。保留指针不会自动允许 P/Invoke 或间接调用。
- net35 的两个包内运行库分别在 `tools/net35` 和 `tools/net35-safe`。一个应用的所有依赖应使用同一份运行库。选择模式后重新构建依赖库，避免混用不同布局的 `Span<T>`。
- 原生或栈上的视图借用指针与元素数。数组视图保留数组引用和偏移，已有 `fixed` 在使用期间固定托管引用。`AsSpan` 本身不分配长期固定句柄。`MemoryMarshal.Cast` 和 `AsBytes` 保留别名，数组换类型时使用持有原数组的小对象。`Memory<T>.Pin` 返回的句柄需要释放。不要让视图超过栈帧、内存所有者或固定区域的有效期。CLR 2 缺少现代的引用逃逸检查。
- `NativeMemory.Alloc`、`AllocZeroed`、`Realloc` 和 `Free` 使用同一套 HGlobal 分配器。不要混用外部库的分配器。仍需自行保证地址和长度有效。只对可信输入使用此模式。
- 两版 Standard 均保留 `ref struct` 元数据。需要 `CancellationToken.UnsafeRegister` 和非阻塞注销的代码可以显式映射 `System.Threading.CancellationTokenRegistration` 到 `ILBackport.Registration`。目前支持 `Register(Action)`、`UnsafeRegister(Action<object>, object)`、`Dispose` 和 `Unregister` 这一组调用。程序集边界也要使用一致映射。

运行 `./test-native.ps1` 可检查 x86/x64 CLR 2 下的 GC、内存别名、非对齐访问、栈分配和安全模式拒绝路径，以及 .NET Core 3.1 下两版 Standard 的引用类型约束和取消操作。

## InlineArray 的局部视图

net35 和 wp7 会保留结构体的值复制语义。一般的内联数组展开成相同类型的字段，单次索引可以直接取对应字段的地址。两条额外的转换规则只处理能证明视图不会逃逸的局部变量。

| 输入 IL | safe，包括 wp7 | net35 unsafe |
| --- | --- | --- |
| 编译器逐项写入常量的局部缓冲，用 `Span<byte>` 或 `Span<int>` 多次直接读写 | 借用数组，按实际元素个数构造视图，避免暴露桶的剩余空间 | 从顺序布局的局部值取得栈地址，按指针与元素个数构造视图 |
| 具体的局部值直接传给同模块静态同步写入方法，最多 32 个元素，方法只通过索引写入该视图 | 把字段复制到借用数组，在正常返回后写回字段 | 在原局部值上直接写入 |

同一个借用点在一次方法调用中最多租一次，循环复用该槽位。不同借用点和递归调用各自持有数组。归还位置取整个方法的出口，生成的 `finally` 覆盖提前返回和异常。私有池每个元素类型、每种桶大小至多保留一份数组，缓存前清零。没有尝试把释放点提早到词法作用域结束或最后一次 `ldloc`。当前规则跳过已有异常区的调用方、构造函数和返回指针或托管引用的方法。

若私有嵌套结构的所有方法都只是转换视图，且能验证每个调用点和写入方法，可以内联这些转发并移除原私有方法，详情见报告的 `OmittedMembers`。通过反射发现这些私有方法的场景不适用。对象字段、未固定的外来引用、可能转交视图的未知调用方和公开返回视图的包装方法不适用这些规则。其余已识别的索引或复制按原规则转换，无法证明的用法报告错误。用 `./test-inline.ps1` 检查 IL、异常、循环、非逃逸条件和两种模式。两版 Standard 未启用此池化转换。

## 托管指针与裁剪

- `BytePointers` 先检查方法的求值栈，再改写确认来自 `&byteArray[index]`、`stackalloc byte[n]` 或 `NativeMemory.Alloc(n)` 的局部字节指针。`BytePointer` 保存数组与偏移，支持部分整数循环、加减、按字节读写和 `finally` 内的释放。允许偏移恰好等于数组长度，解引用需要有效下标。`Free` 释放指令上的引用，存储由 GC 回收。内存会清零。数组长度受 `Int32` 和运行时限制。该模式只处理局部指针。跨方法传递需要下面的独立配置。
- `ArrayBuffers` 用类型和私有字段指定拥有 `SafeHandle` 的字节 `MemoryManager`。目前只处理部分分配、取视图、取地址和释放形态，遇到不认识的句柄操作会报错。保留锁、代次和失效通知。托管模式移除原生固定内存槽。`Memory` 及其切片在每次取得 `Span` 时检查所属代次，已借出的 `Span` 和数组地址必须在复用前用完。
- `OmitMembers` 可按名称或完整签名裁剪，`static:*` 选择非构造的静态方法。实例构造函数只允许按完整签名显式删除，且需保留另一个实例构造函数。列出的类型内自动移除依赖这些成员的方法，其他直接调用者标为阻塞。报告的 `OmittedMembers` 包含裁剪项，`Dependencies` 给出类型组之间的边。`CopyCasts` 和 `WriteBackCasts` 只用于核实过的调用方。前者允许拷贝只读输入，后者在紧随其后的同步调用正常返回时写回。临时视图不会持续与源共享存储，调用期间的并发观察和异常退出时的部分写入不受支持。
- 强名称输入默认拒绝。`-UnsignedCopy` 允许在单独目录生成无签名的本地副本，依赖它的程序集要重新绑定。

跨方法的指针转换需要 `-PointerSubset` 和显式入口。参见 [最小配置](../tests/protocol/nodes.json) 和 [对应的源代码](../tests/protocol/Nodes.cs)。此模式会重写签名，仅适用于可信输入和已知内存布局。运行 `.\test-protocol.ps1` 可检查成功转换以及应被拒绝的操作。

### 跨程序集的数组地址

先用 `PointerSubset.Roots` 转换被调库，再让调用方在 `References` 中声明已转换的程序集，并在 `AddressImports` 中指定原类型到目标类型的映射。转换器会查找唯一匹配的静态方法。只为可验证的签名和 IL 模式开启此选项。`Address` 持有数组、字节偏移和访问范围。取同一局部变量地址时共享存储，切片两端的解引用都会检查边界。它不能表示任意原生地址。

`Address` 对已识别的 8 位、32 位整数解引用可以在同一个基元数组上切换访问宽度。转换器先检查切片边界，跨类型和非对齐访问使用 `Buffer.GetByte`、`Buffer.SetByte` 和目标字节序。它没有为任意结构体构造跨类型的 `ref T`。用 `./test-views.ps1` 比较数组转换、复制和共享视图。C# 调用端能通过 `/unsafe-` 编译不保证旧目标存在对应 API，也不保证返回值满足目标类型的布局。

`ReadOnlyBytePins` 只适用于调用方已确认在整个使用期间保持稳定的只读字节来源。通过原生互操作传递地址、依赖未声明结构布局或无法证明的指针运算仍需单独适配。

## CLR 2 的部分基础库适配

`./test-backfills.ps1` 从同一份源码构建现代基线与两种 net35 输入，检查 SHA-256 分段追加和复位、内存切片相等性、排序、数值和枚举、路径、目录枚举、原子读写及任务状态。兼容库按签名提供子集，`IncrementalHash` 仅支持 SHA-256。目录枚举在开始遍历时用旧版 `GetFiles` 读取整个结果集。桌面 unsafe 模式可保留 `Unsafe.AsRef<T>(in T)` 的同类型托管引用，这项规则不适用于指针重载和跨类型的 `Unsafe.As<TFrom,TTo>`。

打包后运行 `./test-addresses.ps1 -Feed ./out/feed -PhoneRefs <SDK 引用目录>`，检查跨库调用、局部别名、`finally` 和切片边界。脚本在 CLR 2 执行用例，并对手机输出进行 SDK 检查。
