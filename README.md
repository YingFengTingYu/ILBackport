# ILBackport

在构建时用 Mono.Cecil 将现代托管程序集重写到 .NET Framework 3.5、Windows Phone 7.1 或 .NET Standard 2.0。目标机由原平台 CLR 执行 IL。转换器、运行库和游戏样例分开，编译器不包含游戏名或引擎类型白名单。

## MSBuild 与本地 NuGet

在 Windows 上用 `.\pack-build.ps1` 生成 `out\feed\ILBackport.Build.0.1.0.nupkg`。把 `out\feed` 添加到本机的 NuGet 源。在需要转换的每个现代项目中直接引用该包。

```xml
<PropertyGroup>
  <ILBackportTarget>net35</ILBackportTarget>
</PropertyGroup>
<ItemGroup>
  <PackageReference Include="ILBackport.Build" Version="0.1.0" PrivateAssets="all" />
</ItemGroup>
```

保留现代 TFM 和原有项目引用。例如 Direct3D9 项目在 Release 下将转换结果写入 `bin\Release\ilbackport\net10.0-windows\net35\WindEngine.Graphics.Direct3D9\`，内含配套 Core 和兼容 DLL。仅在构建成功后使用该目录。旧宿主直接面向 3.5 编译，引用这些 DLL。`build.json` 记录输入和输出的哈希，`*.report.json` 记录所选类型和明确排除的操作。

- `build/ILBackport.Build.targets` 跳过设计时构建。按程序集名选择包内配置，其他项目默认使用严格的 net35 配置。`ILBackportProfile` 可以指定自定义 JSON。`ILBackportClrDir` 和 `ILBackportRefDir` 可以覆盖 CLR 2 及 3.5 引用程序集目录。包内不接受 `CompatibleOnly`，所选根类型及其依赖闭包必须通过。
- `.\test-d3d9.ps1` 导出 WindEngine `e10c376`，测试原生调用及原包 Direct3D9 硬件绘制。`.\test-build.ps1` 另导出 Flipside `ece3405`，在三个实际项目的隔离副本上验证本地 NuGet。测试机需有这两个提交、Flipside 使用的本地 WindEngine 包和已还原的外部依赖。Builder 和转换工具均运行在现代 .NET 上。
- `profiles/d3d9-core.json` 只选择 2D 依赖，排除了字体及文本入口。`profiles/d3d9.json` 保留原生 stdcall，并用独立托管库 `ILBackport.Desktop.dll` 适配桌面 API。已验证上传、绘制、半透明混合、呈现及 32 位颜色读回。未覆盖的三角形提交、自定义效果常量和网格入口显式报错。此驱动实验与现有 Flipside 窗口的软件合成及 SharpDX 呈现分开验证。详细结果见 [验收记录](VALIDATION.md)。

## 转换自己的程序集

在 Windows 上用 PowerShell 7 和安装了 .NET 10 引用包的 SDK 执行。ILBackport 自身运行于 .NET 10。下面的路径假设 WindEngine、Flipside 和 ILBackport 在同一父目录下。

```powershell
.\convert.ps1 .\Example.dll .\out\example35 net35
.\convert.ps1 .\Example.dll .\out\example71 wp7 -PhoneRefs .\out\sdk\refs
.\convert.ps1 .\Example.dll .\out\example20 netstandard2.0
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

```powershell
$engine = '..\WindEngine\src\WindEngine\bin\Release\net10.0\WindEngine.dll'
.\convert.ps1 $engine .\out\strict wp7
.\convert.ps1 $engine .\out\subset wp7 -CompatibleOnly -DropResources
.\convert.ps1 $engine .\out\clock net35 -Include WindEngine.App.FrameScheduler -DropResources
```

若直接调用 `dotnet src/bin/Release/net10.0/ILBackport.dll`，五个参数依次为输入 DLL、已有目标运行库的输出目录、目标核心库目录、扩展引用目录和配置 JSON 或目标名。`profiles/wind.*.json` 是引擎专用的兼容子集配置。普通 `convert.ps1` 使用 `profiles/<目标>.json`，不会自动应用引擎的成员裁剪或缓冲区替换。`flipside/*.json` 单独指定游戏资源适配与数值映射。`verify` 子命令接受包含目标 DLL 的目录、手机引用目录和不带扩展名的程序集名列表。

## 数组、指针与依赖

- `BytePointers` 先检查方法的求值栈，再改写确认来自 `&byteArray[index]`、`stackalloc byte[n]` 或 `NativeMemory.Alloc(n)` 的局部字节指针。`BytePointer` 保存数组与偏移，支持部分整数循环、加减、按字节读写和 `finally` 内的释放。允许偏移恰好等于数组长度，解引用需要有效下标。`Free` 释放指令上的引用，存储由 GC 回收。内存会清零。数组长度受 `Int32` 和运行时限制。该模式只处理局部指针。跨方法传递需要下面的独立配置。
- `ArrayBuffers` 用类型和私有字段指定拥有 `SafeHandle` 的字节 `MemoryManager`。目前匹配 `NativeResidentBuffer` 使用的分配、取视图、取地址和释放形态，遇到不认识的句柄操作会报错。保留锁、代次和失效通知。旧平台没有原生固定内存槽。`Memory` 及其切片在每次取得 `Span` 时检查所属代次，已借出的 `Span` 和数组地址必须在复用前用完。
- `OmitMembers` 可按名称或完整签名裁剪，`static:*` 选择非构造的静态方法。实例构造函数只允许按完整签名显式删除，且需保留另一个实例构造函数。列出的类型内自动移除依赖这些成员的方法，其他直接调用者标为阻塞。报告的 `OmittedMembers` 包含裁剪项，`Dependencies` 给出类型组之间的边。`CopyCasts` 和 `WriteBackCasts` 只用于核实过的调用方。前者允许拷贝只读输入，后者在紧随其后的同步调用正常返回时写回。临时视图不会持续与源共享存储，调用期间的并发观察和异常退出时的部分写入不受支持。
- 强名称输入默认拒绝。`-UnsignedCopy` 允许在单独目录生成无签名的本地副本，依赖它的程序集要重新绑定。桌面和手机构建使用同一个编译器转换 NLayer、SharpZipLib 的 Inflater 依赖闭包、StbImageSharp 的结果类型以及项目中的 `ports/Png`，再转换引用它们的引擎。相关许可随包附带。运行以下命令可另外转换未经专门裁剪的其余依赖的兼容子集。它们单独输出到 `partial`，不参与游戏打包。

```powershell
# 先执行相应的 build.ps1 或 build-wp7.ps1
.\build-dependencies.ps1 -Target net35 -All
.\build-dependencies.ps1 -Target wp7 -All
```

## 跨方法指针与 TrueType

`-PointerSubset` 接受一个 JSON 文件，用于严格转换独立程序集内的一组方法。它会改变指针签名，调用者需要按新签名编译或降级。只支持 net35 和 wp7。以下示例从 WindEngine 解析的同版 NuGet 包提取 TrueType 子集。实际构建脚本从 `project.assets.json` 定位程序集。

```powershell
$stb = "$env:USERPROFILE\.nuget\packages\stbtruetypesharp\1.26.13\lib\net8.0\StbTrueTypeSharp.dll"
.\convert.ps1 $stb .\out\truetype35 net35 -PointerSubset profiles\truetype.json -DropResources
.\convert.ps1 $stb .\out\truetype71 wp7 -PointerSubset profiles\truetype.json -DropResources
```

- `Roots` 指定方法入口，可用唯一的 `类型::方法` 或完整 Cecil 签名。转换器跟踪同模块的调用、字段、声明类型、静态初始化和虚方法。输出只保留所选方法闭包，不保留属性和事件元数据。`tests/protocol/nodes.json` 是独立于字体的最小示例。
- 普通指针变成 `ILBackport.Address`。它保存数组所属的存储块和字节偏移，分配时逻辑空间清零，第一次访问时按元素类型分配数组。顺序布局结构体使用逻辑大小，指针槽按四字节计算。解引用检查偏移、元素宽度、数组类型和释放状态。`Borrow` 用从零开始的参数下标声明同步借用，用托管引用传递。指针的指针只支持对地址槽的引用。控制流合并时要保持相同的求值栈类型。
- `Intrinsics` 将签名明确的内存函数绑定到分配、释放、同类型复制和清零操作。Stb 的临时边表使用独立的 GC 存储块，原池结束时不再需要统一释放。`Redirect` 将内部调用改接到相同签名的本模块函数。当前字体配置保留 Stb 的轮廓分派和递归，支持样例中的 TrueType、CFF 和 CFF2 路径。
- `-FixedCalls` 对应调用方配置中的签名数组。当前识别 Roslyn 固定字段后立即调用静态方法的模式，将首个参数变为 `ref`，并支持空指针或单元素局部结构体在同步返回时写回。WindEngine 的 `GlyphAtlas` 通过这条路径调用已转换的 Stb 矩形打包器。
- 配置者需要确认借用语义、分配器用途和输入格式。不能把地址当整数、混用元素类型或依赖真实机器布局。任意指针深度、未识别的异常控制流、泛型方法闭包和任意块操作仍不支持。`PointerSubset` 不与 `-CompatibleOnly`、`-Include` 或 `-Exclude` 混用。此模式只适用于可信代码和资源。

## 图片与文字

- 桌面和手机的引擎配置保留了 `ImagePixels.TryDecode` 和软件光标。原始 PNG 随游戏打包，解码时将 StbImageSharp 的两个工厂调用重定向到 `ILBackport.Images.Png`。该实现按行解压，支持非交错的 8 位 RGBA、RGB、灰度加 Alpha，以及 1、2、4、8 位的灰度和索引色。输出为 RGBA，限制为 16 Mi 像素，每块最多 64 MiB。未移植 Stb 的指针解码器，暂不支持 JPEG、GIF、16 位通道或交错 PNG。
- Flipside 的 `empty.png` 有过期的 IDAT CRC。为兼容原始资源，解码器允许 IDAT 的 CRC 不匹配，仍校验 zlib 数据流的 Adler-32、其他块的 CRC 及行数。请勿用它判断 PNG 文件是否完全符合规范。
- `text-assets.ps1` 只在 Flipside 与独立字体回归构建中生成 `wind-embedded.json`，将 Unicode 18 表、OpenType 语言映射及泰语、缅甸语词典嵌入 `Legacy.dll`，把独立读取调用转到 `ReadEmbedded<T>`。通用 `convert.ps1` 和下文的文本框使用无内嵌数据的运行库。

- 两个旧平台随包提供 `StbTrueTypeSharp.dll` 和 `WindEngine.Fonts.Legacy.dll`。后者的 `TrueTypeRasterFont` 接受独立 TrueType 字体数据，`Rasterize` 返回单个字形的度量及覆盖率，`GlyphMask.Draw` 能在数组驱动上着色并绘制。示例见 WindEngine 的 `src/platforms/Legacy.md`。仅处理默认轮廓，不支持 CFF、可变轴实例、彩色字形和自动塑形。Flipside 原有位图文字保持不变，字体夹具只用于验证。

## 运行 WindEngine 文本框

从 ILBackport 目录运行，需要下文的桌面、手机引用和相邻的游戏、引擎工作区。

```powershell
.\test-editor.ps1
.\out\editor35\WindEditor.exe
```

只构建可用 `.\build-editor.ps1`。它复用现有两平台构建，输出桌面示例和 `out\WindEditor-wp71.xap`。已完成构建时可用 `.\test-editor.ps1 -SkipBuild` 复测。WP7 使用屏幕按键，桌面另支持键盘、鼠标拖选、右键菜单和 Ctrl+A/C/X/V/Z/Y。剪贴板只在应用内共享，示例没有接入系统输入法预编辑或手机原生键盘。

```powershell
.\test-memory.ps1 -Trials 5 -Window
.\test-editor.ps1 -SkipBuild -Content
.\out\editor-content35\WindEditor.exe
```

- `test-memory.ps1` 启动独立的计时、资源、重复打开和大数组检查进程。默认检查 `out\editor35`，也可传 `-Directory out\editor-content35` 或已换绑的 CLR 2 目录。`-Window` 额外采样 WinForms/D3D9 进程，只适用于桌面宿主。安装目录里须有匹配的 DLL。测试工具用的强制回收和反射排查不进入应用。
- `build-editor.ps1` 还调用现代 WindPack 的 `content … full`，从同一批目录和 bundle 生成一份 `Game.content`。单文件版使用独立的输出目录，WP7 产物为 `out\WindEditor-content-wp71.xap`。桌面默认优先识别归档，WP7 单文件宿主显式调用 `ResourceManager.FromArchive(TitleContainer.OpenStream("Game.content"))`。流所有权随归档转移，所有打开的视图关闭后才释放底层流。

- `editor/pack.ps1` 使用 WindPack 的 `bundle` 命令处理引擎原有的 `assets/engine.pack.json` 和示例的 `editor/pack/editor.pack.json`。`engine.catalog` 包含引擎默认字体和语言数据，`editor.catalog` 包含 Roboto、Noto Sans Arabic、正文样式和初始文本。字体源文件只进入构建目录。两份目录、各自的 `.files` 及按 SHA256 命名的 `.bundle` 一次生成，原样复制到三个应用的 `wind-assets`。许可随附在 `licenses` 下。
- `editor/Editor.cs` 以引擎已有的友元程序集名 `WindEngine.FontSmoke` 编译一次，两个目标都严格转换该程序集。宿主用友元权限接入 UI 服务，测试还读取实际塑形结果。引擎本身使用兼容子集。`ResourceManager.MountAssetCatalog` 挂载两个目录，`FontStyleLoader` 解析样式和字体依赖，`FontCatalog.Create` 创建字体。原引擎的 `FontFace`、OpenType 塑形、`GlyphAtlas`、`UiRoot` 和 `UiTextInputNode` 负责排版和绘制。桌面以默认路径打开 `wind-assets`，WP7 显式传入 `TitleContainer.OpenStream`，需要可定位的流。
- .NET 10 保留 ZstdSharp 和引擎原始 JSON 解析。旧目标将 `ZstdSharp.Decompressor` 绑定到 `ports/Zstd` 编译降级的托管实现，支持 WindPack 使用的单帧、无外部字典的 Zstandard 数据。帧格式与熵表依据 [RFC 8878](https://www.rfc-editor.org/rfc/rfc8878.html)。这条路径不提供压缩、流式拼帧或字典 API。旧宿主向 `FontStyleLoader` 传入严格的 `FontStyleReader`，仅支持 `version`、`font`、`fallback`、`palette_index` 和 `line_spacing_offset`，其他字段显式报错。完整样式仍由引擎校验。
- 旧宿主选择 `FontAssetLoader(preferResidentStorage: true)`，让支持 `ResourcePayloadUsage.Resident` 的包解压到共享的字体缓冲区，最后一个租约归还后撤销旧视图。`ArrayGraphicsDriver.CompactGlyphAtlases` 保留原排布与采样，只为已用行及增长空间分配数组。两个选项默认关闭。测量方法、跨目标数据及限制见 [验收记录](VALIDATION.md)。
- `RejectBodies` 保留签名并在调用时抛出具名的 `NotSupportedException`。两端仍排除 `FontFace.LoadSvg`，WP7 不提供默认桌面目录。旧配置不发布归档，WP7 通过流打开归档。3.5 的 `PositionedReader` 映射只用于由应用独占、可定位的只读文件流，按偏移读取后恢复原游标，不支持其他原生句柄操作。
- 保留 `ResourceRef.LoadAsync` 和原版 `AppLoop`。独立管理器在 `using (loop.Enter())` 内发起请求，由所属线程持续调用 `loop.Pump()`。测试覆盖多步字体依赖、取消、释放、重试、缓存和关停。示例窗口启动仍同步加载，旧目标尚未接入完整的 `Application`。兼容库支持本路径的 `WaitAsync`、`Unwrap`、显式取消和直接回调，未提供定时取消、链接令牌源、完整的执行上下文流转或通用调度器。
- `test-editor.ps1` 验证 XAP 中各 DLL 的 SDK 引用，然后解压到独立目录，换绑引擎、示例、加载器和依赖，在 CLR 2 对照布局、状态和像素。XNA 入口、手机显示和硬件输入只经过交叉构建，设备实测仍需真机或模拟器。`.NET Standard 2.0` 只跑原有回放回归。

## 构建与运行 Flipside

需要本地 WindEngine NuGet 包源和 Flipside 自带的 NuGet.Config。游戏逻辑按其项目引用编译，转换的引擎取自相邻 WindEngine 工作区的 Release 输出。可用 `-WindEngine` 和 `-Flipside` 覆盖路径。`-SkipInput` 复用两个项目已有的 Release 及 obj 目录。游戏代码和资源继续由原仓库提供。构建产物、SDK、NuGet 包都不进 Git。

### .NET Framework 3.5

启用 Windows 的 .NET Framework 3.5 功能，准备 3.0 和 3.5 引用程序集。脚本从 NuGet 获取固定哈希的 SharpDX 2.6.3，使用其中的 net20 版。安装 .NET 10 及 Windows Desktop 运行时用于编译资源。

```powershell
.\build.ps1
.\out\win35\Flipside.exe
```

也可以将 `out/Flipside-net35.zip` 解压到另一台具备 .NET Framework 3.5 和 Direct3D 9 的 Windows 机器，运行其中的 Flipside.exe。鼠标选菜单和赛道，Enter 选择默认项。玩家一用左右方向键驾驶、上键跳跃，玩家二用 A、D、W。P 或 Esc 暂停和继续，F11 切换全屏。本地开放 15 条赛道，最快单人夺冠时间保存在 `%LOCALAPPDATA%\Flipside35\records.txt`。

在 Windows 交互式桌面运行 `.\test-play.ps1`，可从实际窗口验收第一条赛道。已有本版构建时加 `-SkipBuild`。测试会启动两次 `Flipside.exe`，合计约 85 秒。请保持游戏窗口获得焦点，避免操作键鼠、调整窗口或切换应用。测试按当前帧向该窗口发送 Enter、方向键和 Esc。失焦会触发正常暂停，系统过载也可能错过转向时机。

测试参数 `--window-test` 选择独立的静音存档和日志目录。游戏仍通过 WinForms 消息循环、实际经过时间和原始比赛逻辑更新。测试先赢得三圈单人赛、回标题并关闭窗口，再开进程进入选关页，核对成绩文件、读回数值和时间标签像素。截图、按键、加载的程序集、SHA256 与存档留在 `out\play-<随机编号>`。常规启动继续使用个人存档。

### Windows Phone 7.1

手机引用目录需包含 WP7.1 的 mscorlib 2.0.5.0、System、System.Core、System.Xml、System.Xml.Linq、System.Windows，以及 Microsoft.Xna.Framework、.Game、.Graphics、.Input.Touch。使用 SDK 的手机引用程序集。若已有英文 Windows Phone SDK 7.1 离线镜像，可用 7-Zip 提取引用，无需运行安装程序。

```powershell
.\get-phone-refs.ps1 -Iso D:\SDK\WPSDKv71_en1.iso
.\build-wp7.ps1 -PhoneRefs .\out\sdk\refs
```

输出为 `out/Flipside-wp71.xap`，XNA 入口为 `Flipside.Desktop.Phone`。触摸菜单，比赛时左右各三分之一控制方向，中间三分之一跳跃。分屏时上下半区分别控制两个玩家。系统返回键用于暂停、返回或从标题页退出。音乐和音效使用 XNA SoundEffect，记录使用独立存储。手机端直接按需解码 PNG，缓存上限 18 MiB。设备启动、触控、音频、内存和性能仍待真机或模拟器验证。

### .NET Standard 2.0

`.\build-standard.ps1` 生成类库和回放驱动，使用 NETStandard.Library 2.0.3 与 System.Memory 4.6.3。标准版的运行验证使用本机 .NET Core 3.1 宿主。

## 验证

| 命令 | 检查内容 |
| --- | --- |
| `.\test-play.ps1` | 实际桌面窗口通过菜单进入第一关，自动驾驶三圈，核对结算、退出和跨进程读档 |
| `.\verify.ps1 -Standard` | 重建桌面和标准版，检查异步、切片、默认接口、内联数组、MTRand 和视口，调用可用的 PEVerify，读回 D3D9 画面并对照 .NET 10 回放 |
| `.\verify.ps1 -AllFinishes` | 额外检查 15 份三圈双人输入录像 |
| `.\test-phone.ps1` | 在完成桌面验证和手机构建后，从 XAP 取出 DLL 和手机资源，换绑到 CLR 2，比较截图及 4800 帧回放 |
| `.\test-protocol.ps1` | 将独立的 .NET 10 测试程序集严格降级到 CLR 2 并执行 |
| `.\test-fonts.ps1` | 比较五种字体的字形度量、覆盖率、彩色合成与原引擎图集打包，基准使用 NuGet 原版 Stb 和 .NET 10 |
| `.\test-editor.ps1` | 核对 WindPack 目录、压缩帧、解压内容哈希与资源租约，比较编辑器五帧像素、D3D9 读回、TIFF/PNG 字体位图、CFF2 和 COLR v1 |
| `.\test-engine.ps1` | 对比 .NET 10 和降级引擎的输入、视口、随机数、数组缓冲区、光栅化、相机、MP3 混音、1009 张 PNG 像素、软件光标和文字处理 |

[测试环境、结果和限制](VALIDATION.md)

## 已覆盖的范围

- 旧平台的 Span 以 ArraySegment 保存视图和偏移，保留按引用写回。识别到装箱后直接作为集合传递的 ArraySegment 时，用共享原数组的 IList 视图保持偏移和写回。桌面 3.5 的 List 视图需要完全信任。WP7 将 List 映射到自有的托管序列，避开对私有字段的反射。标准版使用 System.Memory。
- 转换器重定向部分 BCL API，处理识别出的 stackalloc、静态字节数据和 init 访问器。内联数组使用独立字段与调用点索引分派，保留结构体值复制。简单默认接口方法迁移到静态辅助方法，本程序集内缺少实现的类型获得转发方法。跨程序集支持已降级引用中的直接非泛型接口。复杂泛型约束和不能安全改写的 Span 别名仍有限制。
- 通用兼容库和 Flipside 两个宿主均用 `/unsafe-` 编译。独立的原包 Direct3D9 实验允许桌面原生互操作，辅助 DLL 使用 `/unsafe+`。异步支持 Task、Task<T>、TaskCompletionSource<T>、Yield、部分 ValueTask 和对应等待协议。取消、调度、ExecutionContext 和完整 TPL 语义仍不齐全。数值库只为已覆盖的运算提供实现，Wide 限于非负的 256 位以内中间值。
- `WindEngine/src/platforms` 中的 WinForms 和 WP7 宿主使用引擎的 `IGraphicsDriverHost`、`IInputSource`、视口和帧调度器。Flipside.Game.dll 提供物理、AI、比赛、摄像机和绘制命令。`flipside/` 实现资源、菜单、存档、声音和软件混合。GPU 负责最终纹理或表面的缩放与显示。
- 桌面和手机使用引擎的 `ArrayGraphicsDriver` 管理帧缓冲区，并执行清屏和普通等大精灵绘制。驱动通过 `DrawingContext`、`RenderDevice` 和 `TriangleBatchRenderDevice` 支持二维绘图和离屏目标。旋转、缩放、特殊混合和游戏字形继续用 Flipside 适配代码。三维数学与网格接口可以转换，数组驱动只绘制二维图元。
- 完整 WindEngine 还不能严格转换。完整应用生命周期、部分应用与 UI 服务、原生解码、着色器文件装载等仍有缺口。引擎配置移除了部分成员，包括通用结构体常量更新、流的异步入口和 WindFX 序列化。样例未移植 Flipside.Client 的全部效果、联机和解锁流程。WP7 目前完成了交叉构建和桌面对照测试。
