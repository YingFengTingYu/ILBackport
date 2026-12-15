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

当精简库显式裁掉关联宿主的方法时，可用 `"OmitMembers": { "Loop": ["Attach", "disposal-only:get_Host"] }` 保留循环的空值检查、异常过滤和释放逻辑。转换器要求属性属于密封类，读取器为内部或私有成员。如果类内仍有读取，就要求自动属性具有私有写入器，宿主直接实现 `IDisposable`，且保留的代码只能写入 `null`。通过检查后，转换器用私有 `IDisposable` 字段替代属性，保留对 `Dispose()` 的直接调用和 `Action` 回调。发现仍可写入实例、引用逃逸或无法确认的用法时，转换失败。类内已无读取时按普通成员裁剪处理。完整宿主无需启用此选项。

默认严格模式会在有不兼容项时返回失败，输出 `*.dll.report.json`，不写本次 DLL。已存在的旧文件不代表本次成功。`-CompatibleOnly` 才会输出通过静态检查及传递依赖检查的类型组。每个顶层类型和它的嵌套类型视为一组，计数包含 `<Module>` 和编译器生成类型。报告列出可保留类型、直接阻塞的成员或指令，以及依赖了阻塞类型的其他类型。静态检查无法覆盖反射查找、运行时布局和程序语义。

若直接调用 `dotnet src/bin/Release/net10.0/ILBackport.dll`，五个参数依次为输入 DLL、已有目标运行库的输出目录、目标核心库目录、扩展引用目录和配置 JSON 或目标名。 `profiles/<目标>.json` 是 `convert.ps1` 的基础配置。`verify` 子命令接受包含目标 DLL 的目录、手机引用目录和不带扩展名的程序集名列表。

## CLR 2 的可选依赖

在 JSON 的 `FrameworkReferences` 中列出 `System.Drawing` 或 `System.Windows.Forms` 时，工具从 CLR 2 目录解析对应程序集。MSBuild 同时跟踪所用文件的内容哈希。XML 转换仅接受直接设置常量 `DtdProcessing.Prohibit` 的调用，改写为 `ProhibitDtd = true`。其他模式和动态参数仍会报错。

包内的 `tools/net35/ILBackport.Zstd.dll` 供原生 Span 模式按需使用。它支持有界、无字典的单帧解压。把该文件列入 `ILBackportSupport`，在配置的 `References` 中加入 `ILBackport.Zstd`，按需要把源类型映射到 `ILBackport.Compression.Decompressor`。转换器仍会逐个检查调用签名。默认项目不复制该文件。

## 指针策略

`net35`、`netstandard2.0` 和 `netstandard2.1` 默认保留受支持的 unsafe IL。可使用 PowerShell 参数 `-AllowUnsafe:$false`、JSON 属性 `"AllowUnsafe": false` 或在五个 CLI 参数后追加 `--allow-unsafe=false`。使用 MSBuild 时用 `ILBackportAllowUnsafe` 控制，项目属性优先于配置文件。报告字段 `AllowUnsafe` 记录实际生效的模式。

- `wp7`、`ArrayBuffers`、`PointerSubset`、`FixedCalls` 和 `AddressImports` 等显式托管地址规则默认选用托管转换，强制开启 unsafe 会失败。`DesktopInterop` 只在开启 unsafe 的 net35 上可用。P/Invoke 和非托管 stdcall 仍要求显式许可。unsafe net35 也支持静态托管函数指针的默认调用约定，参数限于受支持的指针、数值类型和本地枚举。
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

## net35 的同步借用

在允许 unsafe 的 net35 和 netstandard2.0 配置中加入 `"InferNativeInlineBorrows": true`，可以让转换器自动寻找私有嵌套内联数组的同步借用。支持顺序布局、元素不含托管引用、长度可验证的编译器投影及简单转发方法。栈上局部变量和局部结构体的字段原地取址。经由稳定的 `ref` 参数访问字段时，在方法入口固定该参数。同一参数的多次访问共用一个固定局部变量，所有正常返回点清空它，异常退出随栈帧释放。两条路径都无需租借数组。

转换器在改写前跟踪视图、视图变量的地址和元素引用。分支合流和循环会合并可能的来源。同模块直接调用会继续分析方法体，若辅助方法返回切片或元素引用，调用方会重新检查返回值的后续用途。递归调用也要等参数和返回值的来源稳定后才算通过。没有把可复用的局部变量清零当成其他引用失效的依据。

借用链中遇到字段保存、未验证的外部调用、委托、裸指针捕获或异常处理区时，转换器拒绝该链并报告方法和 IL 位置。入口方法限于无异常处理区的非泛型普通方法，返回视图的入口由下一节的规则单独处理。未知模式仍须通过其他转换规则。旧配置可继续用 `NativeInlineBorrows` 指定入口，已指定的入口也须通过同样的检查。这两项不能同时启用。

报告的 `InlineBorrows.Sites` 记录原方法和 IL 偏移。`CheckedParameters` 给出跟踪的参数位置，实例方法从接收者算起。`ReturnedAliases` 列出向调用方转交视图或元素引用的辅助方法。`StackSites`、`PinnedSites` 统计静态使用点，`PinLocals` 统计实际生成的固定局部变量。用 `test-inline-borrows.ps1` 对照现代和 CLR 2 双位宽结果，并检查拒绝用例。

## net35 的内联数组返回值

在允许 unsafe 的 net35 或 netstandard2.0 严格转换中启用 `"LowerSpanReturns": true`，可让受支持的方法返回指向首元素的托管引用，同时增加 `out int viewLength`。CLR 可以在求值栈和局部变量中跟踪这种引用。普通结构体字段不能保存它。保存指向未固定对象的裸地址会在 GC 移动对象后失效。Standard 2.0 需要带有 `NATIVE_ALLOC` 的配套运行库和 System.Memory。Standard 2.1 可以直接用 `MemoryMarshal.CreateSpan` 和 `CreateReadOnlySpan` 从顺序展开的字段生成视图。转换器验证编译器方法体、元素类型和长度常量，保留原返回签名。

这会改变旧版副本的二进制接口。原始 `Span<T> Edit()` 和 `ReadOnlySpan<T> Inspect()` 的直接 net35 调用方可用支持 ref 返回的 Roslyn 编译以下写法。

~~~csharp
ref int first = ref values.Edit(out int length);
ref readonly int read = ref values.Inspect(out int count);
if (length != 0) first = 42;
~~~

现代调用方可以保留原写法。先转换生产库，在调用方配置的 `References` 中列出生产库并提供其降级 DLL。若中间库也需要转交视图，也要启用 `LowerSpanReturns`。转换器检查生产库的方法标记、读写模式和实际签名。报告的 `SpanReturns` 列出原签名及转换结果。

- 只识别已验证的编译器转发体和顺序布局。元素不得含托管引用。复制内联数组时仍按值复制全部字段。借用和切片没有新建元素数组，也没有需要归还的池槽。
- 支持通过 ref 参数、静态字段、类对象字段和数组元素直接返回已知视图。局部视图支持单次赋值、`Length`、`IsEmpty`、简单下标读写和一至两个参数的 `Slice`。切片保留引用及自己的长度，空切片不能解引用。元素地址的短暂固定只发生在算地址或执行受支持的同步复制时。
- 对返回栈上局部变量的视图、未知调用、未经验证的指针转换、视图装箱、重赋值和复杂控制流，转换器会拒绝无法证明的用法。此模式没有实现任意 ref struct 或任意 Span 返回。可以同时启用同步借用规则。
- `test-span-returns.ps1` 用本地包验证生产库、中间库、消费程序和直接 net35 调用方。默认模式、net35 托管模式和 WP7 不开启此接口变换。

### 托管目标的内联数组索引

WP7 和关闭 unsafe 的 net35 可在生产库的严格配置中启用 `"LowerInlineIndexes": true`。它会改变二进制接口。对顺序布局、元素无托管引用的非泛型内联数组，转换器检查编译器生成的视图转发体，将 `Span<int> Edit()` 展开为 `int Edit(int index)` 和 `void Edit(int index, int value)`。只读视图只提供读方法。`SpanReturns` 记录转换后保留的读方法。读写按下标检查边界并直接访问原字段，结构体副本保持独立。

先转换生产库，再把它列入调用方的 `References` 并提供转换后的 DLL。调用方可直接针对新接口编译。对从现代 IL 转换的调用方，支持保存在单次赋值局部变量中的视图、简单下标读写、`Length`、`IsEmpty` 和存入新局部变量的 `Slice`。原对象的托管引用只保留在调用方栈帧内。切片只保存偏移和长度，无须租用元素数组。跨库转交、捕获或返回视图等未验证的使用方式会阻止转换。

`test-inline-indexes.ps1` 对照 .NET 10 与 CLR 2 双位宽执行结果，并以 WP7 SDK 引用检查产物。安装 NETFX 4.8 Tools 时还对 net35 托管模式的测试程序集执行 PEVerify。SDK 检查不代表手机端运行结果。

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

`./test-backfills.ps1` 从同一份源码构建现代基线与两种 net35 输入，检查 SHA-256 分段追加和复位、内存切片相等性、排序、数值和枚举、路径、目录枚举、原子读写及任务状态。兼容库按签名提供子集，`IncrementalHash` 仅支持 SHA-256。目录枚举在开始遍历时用旧版 `GetFiles` 读取整个结果集。

桌面 unsafe 模式保留 `Unsafe.AsRef<T>(in T)` 的同类型托管引用。`Unsafe.Add` 和 `AddByteOffset` 的受支持重载在托管引用上做偏移计算。`AreSame` 和 `ByteOffset` 直接比较、相减两个地址。传入原生指针时，`AsRef<T>`、`Read<T>` 和 `Write<T>` 先检查 T 不含托管引用。调用方仍须保证原生缓冲区的长度、对齐和生命周期。

`Unsafe.As<TFrom,TTo>(ref value)` 默认要求静态布局检查通过。对含开放泛型参数的调用，可以在 net35 原生模式显式启用 `CheckedGenericCasts`。运行时按实际类型检查两边都不含托管引用且等宽，否则抛出 `ArgumentException`。返回值为可随 GC 移动的内部引用。此选项不允许把数组对象改成不同的运行时类型。对 `Unsafe.As<T>(object)` 显式启用 `CheckedObjectCasts` 才会对特定类和带引用类型约束的泛型参数生成 `castclass`。不兼容的对象会抛出异常。

异步方法继续使用编译器生成的状态机。兼容库用任务实现部分 `ValueTask` 构建器和等待器，用线程池执行缺少异步重载的同步流操作。取消可阻止尚未开始的工作，已经在进行的同步系统调用可能要等到它返回。并行遍历接受并发上限和取消令牌。数值向量的兼容实现使用标量运算。

桌面版 `CancellationTokenSource` 支持构造时设置期限及 `CancelAfter` 重置和禁用期限。有界通道提供 `TryRead`、`TryWrite`、`TryComplete` 和可取消的 `WaitToReadAsync`。多个等待者可同时收到可读通知，取值仍需调用 `TryRead`。未实现异步等待可写。已编译的状态机可显式把 `PoolingAsyncValueTaskMethodBuilder<T>` 映射到 `AsyncValueTaskMethodBuilder<T>` 并移除编译器使用的 `AsyncMethodBuilderAttribute`。这会保留等待流程，失去构建器的池化效果。

HTTP 适配只覆盖绝对地址的 GET、缓冲读取和按响应头返回的流，使用系统的 `HttpWebRequest`。另有可选的 `tools/net35/ILBackport.WebSockets.dll`，面向可信本地中继。把它作为 `ILBackportSupport` 传入，并在配置的 `References` 中列出 `ILBackport.WebSockets`。这个原生 Span 桌面组件只接受明文 `ws://`。它使用线程池执行阻塞套接字操作，每连接支持并发的一读一写，取消会断开连接。只发送整条二进制消息，支持分片接收、Ping、Pong 和收到关闭帧后应答。单条消息上限 1 MiB。未支持文本、TLS、代理、扩展和主动关闭握手。不要用它传输敏感数据。

需要持久化写盘的 Windows 程序可以显式启用 `DesktopInterop` 并在 `NativeImports` 中允许 `kernel32.dll!FlushFileBuffers`。转换器在调用程序集里生成该导入。`FileStream.Flush(true)` 会先刷新托管缓冲并在持有文件句柄时请求系统刷新。未授权该导入的配置仍会报告缺失的重载。

CLR 2 上 `IEqualityComparer<object>` 不能直接作为 `IEqualityComparer<TKey>` 调用。若字典或 HashSet 构造函数的最后一个参数直接来自返回对象比较器的方法、字段、参数或局部变量，转换器可以生成适配器。键须为引用类型。空比较器保留默认行为，引用比较器使用带类型的实例，自定义比较器仍调用原来的 Equals 和 GetHashCode。未实现一般性的泛型逆变。

打包后运行 `./test-addresses.ps1 -Feed ./out/feed -PhoneRefs <SDK 引用目录>`，检查跨库调用、局部别名、`finally` 和切片边界。脚本在 CLR 2 执行用例，并对手机输出进行 SDK 检查。

## 硬件分支优化

net35 和 WP7 转换会把框架 `System.Runtime.Intrinsics` 中 x86、Arm 指令集的 `IsSupported` 以及固定宽度向量的 `IsHardwareAccelerated` 视为 false。仅识别匹配的框架程序集和签名。此规则不作用于 .NET Standard。优化器跟踪求值栈、未取地址的整型及布尔局部变量，只有所有到达路径都给出同一常量才折叠分支。保留条件表达式的副作用、异常处理入口和原有类型初始化。循环回边和引用写入会使结果退回未知。仍能到达的硬件指令需要正常通过目标 API 检查。

对于没有反射调用私有硬件助手的库，可显式设置 `"PruneIntrinsicHelpers": true`。转换器检查被删除分支内的私有静态调用，只移除直接使用硬件指令且没有存活调用、方法地址或同名字符串的受支持助手。动态拼接的反射名称和外部反射无法静态判定。默认保留私有方法。报告的 `HardwareGuards` 列出优化计数和实际删除的助手，删除项同时计入 `OmittedMembers`。运行 `pwsh ./test-guards.ps1` 检查合流、循环、异常、引用写入和拒绝路径。

## Zstandard

在还原 ZstdSharp.Port 0.8.8 后，使用 [zstdsharp.net35.json](../profiles/zstdsharp.net35.json) 转换现代应用选用的 `lib/net9.0/ZstdSharp.dll`。CLR 2 使用原库内置的标量路径。配置允许移除一个私有 SSE 助手。应用的 `References` 中加入 `ZstdSharp`。桌面调用方和原库都需要 unsafe net35 运行库。类型关联的静态内存由当前应用域持有，直到域卸载再由 SafeHandle 释放。手机和安全模式原有的受限解码器仍独立提供。

配置项 `NoOptimization` 列出需要关闭 CLR 2 JIT 优化的精确方法签名。每条必须唯一匹配一个方法体。当前只有原库的 `ZSTD_encodeSequences_body` 需要这个设置，在 CLR 2 x64 上使用字典压缩时可复现访问冲突。运行 `pwsh ./test-zstdsharp.ps1` 检查两种位数与现代原库的互解、截断输入和失效配置。加 `-InputFramework net462` 复测之前的输入。

## 原库裁剪和 JSON

在装有 .NET 10 SDK 和 CLR 2 引用的 Windows 上运行以下命令。脚本从固定版本 NuGet 包的 `lib/net462` 读取输入，在独立目录生成无强名称的副本和报告。建议每次用新的输出目录。

```powershell
pwsh ./build-json.ps1 -Output ./out/json-example
```

输出包含 `Legacy.dll`、`System.Memory`、`System.Text.Encodings.Web`、`Microsoft.Bcl.AsyncInterfaces`、`System.IO.Pipelines` 和 `System.Text.Json`。把它们放在同一目录，在调用方的 `References` 中列出依赖的程序集名。选择同一个 net35 unsafe 配置构建调用方。普通构建包不自动附带这组实验性端口。

[serializer.json](../profiles/json-net35/serializer.json) 和 [pipe.json](../profiles/json-net35/pipe.json) 保留对应 net462 程序集的所有方法。跨库 init 属性统一引用运行库的 `IsExternalInit`。[memory.json](../profiles/json-net35/memory.json) 为共享类型指定 `Legacy.dll` 中唯一的实现，其余类型从公开和受保护的 API 自动追踪依赖。字符串切片在桌面原生模式保留字符串对象、起点和长度。测试覆盖字符串固定、跨段序列、DOM、源生成元数据、普通对象与列表、异步流和管道往返。整数文本匹配只接受已验证的固定模式、选项和超时形状。其他反射类型、自定义转换器、任意正则表达式和完整管道行为仍需单独验证。

| 配置项 | 作用和使用条件 |
| --- | --- |
| `MethodRoots` | 为严格转换的库列出方法完整签名，或用 `类型::方法名` 选取全部公开重载。静态追踪调用、字段类型、初始化器、虚方法和接口槽。反射访问和源生成入口需显式列出。 |
| `PublicApiRoots` | 为严格转换的库保留所有对外可见的类型和公开或受保护的方法，含嵌套类型和无方法的结构体。跳过显式外部类型及其嵌套类型。可用 `MethodRoots` 增补反射入口。与 `StaticContainers` 互斥。 |
| `StaticContainers` | 仅为选定的密封类保留静态存储和方法。遇到需要其实例的调用就报错。 |
| `ExternalTypes` | 将库内指定类型改绑到目标中的同名定义。需检查布局及两边的调用约定。 |
| `EmptyArrayFields` | 把只由类型初始化器建立的特定泛型空数组缓存改写为共享空数组。转换器检查写入次数和读取形状。 |
| `RejectBodies` | 明确指定不可用操作，在运行时抛出 `NotSupportedException`。启用 `RejectAsPlatformUnsupported` 会改用 `PlatformNotSupportedException`。与方法裁剪并用时先替换方法体，再计算依赖。 |
| `PrivateReadOnlyContracts` | 在指定的内部密封类上保留只读接口槽。只适用于已经检查过的隐式实现，调用方不能把该类型当作可变接口使用。 |

## 桌面特定的转换选项

- `ExportInlineArrays` 显式公开列出的顺序布局内联数组实例字段。消费方通过 `References` 加载已转换的生产者，核对字段顺序、元素类型和程序集归属。可处理下标访问及已识别的临时 Span 下标模式。公开字段改变了旧版副本的可见性。
- net35 生产者若同时通过 `OmitMembers` 删除返回整个内联数组视图的公开实例方法，转换器会验证转发方法体，并用内部常量记录其名称、长度和读写模式。同步降级的外部调用方可以把视图保存在单次赋值的局部变量中，使用 `Length`、`IsEmpty` 和简单索引。该变量转换成指向原结构体的托管引用，跨 GC 仍保持别名。直接编译的 net35 程序不能调用被删除的方法。对视图的传参、转交返回和未知用法会导致转换失败。
- `InferNativeInlineBorrows` 自动查找同步借用，`NativeInlineBorrows` 按完整签名指定入口。两者都要求 net35 unsafe，适用范围见“net35 的同步借用”。
- `RoundSingles` 用于 CLR 2 x86 的扩展精度差异。在列出的计算方法中，对识别到单精度右操作数的部分算术结果插入 `conv.r4`。它不保证任意浮点程序与现代运行时逐位一致。
- `SnapshotDictionaries` 在指定方法中对字典快照进行枚举。适用于处理后移除当前键的循环。会额外分配字典，后续键的修改不会反映到快照中。

配置中的方法签名和类型名依赖输入版本。升级输入后检查 `.report.json` 中的裁剪、重定向和拒绝操作，并在实际运行时测试。静态引用解析无法验证所有的访问权限、反射行为和运行时语义。
