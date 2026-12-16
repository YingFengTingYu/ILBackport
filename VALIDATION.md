# ILBackport 验收记录

## 2026-12-16 公开发布 preview.22

[ILBackport.Build 0.1.0-preview.22](https://www.nuget.org/packages/ILBackport.Build/0.1.0-preview.22) 从 `dbbeb2e` 打包，使用 MIT 许可。NuGet 注册信息为 `listed=true`。上传文件的 SHA-256 为 `82FB9FBBF6CD46ED459768069654381364F12F998289986BBDC03BA24C849983`。NuGet.org 加签后下载文件的 SHA-256 为 `65D6997477EB84C0EBFA7376D7F6BBAB7A29E770F95021C192E4429222C61535`。`dotnet nuget verify --all` 通过，除仓库签名外 35 个条目的路径和内容全部匹配。

- 发布前验证包内 README、许可证和桌面原生/托管模式切换，WP7 构建检查 23 项通过。独立调用方的 25 项负例符合预期。换绑 CLR 2 x86/x64 的图片及字节视图通过，PEVerify 仍有元数据警告 `0x801312a0`。
- 发布后，空缓存还原与 WindEngine `76c7fe3e` 常规工作区均从 `https://api.nuget.org/v3/index.json` 获取这份包。独立的桌面示例在 CLR 2.0.50727.9188 上得到 `Score.Limit(123) = 100`。常规 Core 的三个目标均可编译，应用、资源、2D 绘制、输入、布局及事件路由共 80 个检查通过。
- WindEngine 在 `abd8f98a` 之上以一个普通提交接入 WP7 自动转换。平台项目引用精确版本 `[0.1.0-preview.22]`。Core 报告为 759/759，未生成异常占位方法，56 个 Span 返回方法改为索引访问，9 项原生地址相关声明移除。
- 在 WindEngine 根目录运行 `pwsh ./tests/WP7Smoke/Build-Xap.ps1 -PhoneRefs <SDK引用目录>`。主工作区两次外层构建耗时 14.00 秒和 2.56 秒。第二次命中转换缓存，XAP 的 SHA-256 均为 `CAB006DF1ED13AA8C8CB6020F815EB33714DF4FAD2FCF963F99D4F8D6CF592F1`。不同工作区的全新构建可能产生不同哈希。
- WPR 0.2.21 运行上述主工作区 XAP，核验 12 份原始 DLL、独立资源流和第 5、60 帧的 14 个像素。记录到 1,302 次更新和绘制，横坐标 39 与 288 的两次触控及 Back。退出后 WPR 仍提示加载上下文未卸载。未实测真机或微软官方模拟器。本地日志在 `out/linear22/`，包括 `verify-nuget.log`、`main.log`、`main-incremental.log` 及 `wpr-main/result.log`。

## 2026-12-16 WP7.1 自动转换

本地 `0.1.0-preview.22-local` 配合 WindEngine `d2db6a6d` 从普通 Core 项目构建。平台入口和独立调用方均已取消应用专用转换配置。详见[复现步骤、日志和覆盖边界](docs/automatic-wp7.md)。

干净构建与缓存命中的 XAP 哈希相同。WPR 0.2.21 校验 12 份原始 DLL、两条资源流、两帧 14 个像素、左右输入和 Back。独立类库 23 项及手机调用方 25 个负例通过。Flipside 前两条赛道在 .NET 10、CLR 2 x86/x64 和 .NET Core 3.1 承载的 Standard 2.0/2.1 上结算一致。微软官方模拟器和真机未测。下文保留以前版本的记录。

## 2026-12-15 跨程序集混合字段视图

本地 `ILBackport.Build 0.1.0-preview.20` 的版本提交为 `988b076`，包 SHA256 为 `C4D9D87BB51DA6CFED767983139BF0C9E1C2DDE3169B6E9F1F46F5679FB3E284`。独立 WindEngine 工作树 `73341ed2` 只改实验 WP7 引用与说明。游戏沿用 Flipside `13f9320` 的归档，未改动游戏仓库。

### 转换与限制

- `21f0455` 扩展严格托管模式的 `ManagedPackedRecords`。定义程序集按字段宽度、顺序布局的 Pack 或显式偏移规划 1 至 64 字节的结构体。允许可写的定宽整数、float 和 double。用 `References` 引用已转换的类库，在调用方用 `ManagedPrimitiveViews` 选择生产与消费方法。支持整项、单字段、单一定义的局部引用、错位和跨元素切片。转换时校验导入布局，运行时校验 sizeof。
- 首轮 x86 上，改一个无关字节会把浮点字段 `0x7FA12345` 改为 `0x7FE12345`。现在按原位整数传输浮点存储，避免整项复制和部分写回时经过浮点运算。显式布局、私有非序列化的填充字段和浮点别名、显式接口会反映在元数据中，使用默认相等性或反射时应核对其影响。
- 拒绝重叠的源字段、只读字段、非数值字段、泛型或嵌套结构体字段、缺少导出契约和引用逃逸。只读标量快照另有一套支持范围。未提供跨线程并发写入保证。
- `0c0cab1` 选入 WindEngine 的 TriVertex。独立调用程序集修改两项顶点的共享字节和字段，核对原数组、偏移保护、RenderConstantCache.UpdateBytes 命中和失效。此项由测试显式触发。引擎 PrepareTriangles 对三顶点内联数组仍使用复制，未把所有 MemoryMarshal 调用替换为共享视图。

### 复测

1. `test-primitive-views.ps1` 在 .NET 10 和托管 net35 的 CLR 2.0.50727.9188 x86、x64 比较输出，Models 和 Views 均通过 PEVerify。覆盖字段间隙、尾部填充、非零偏移、Pack=1、显式大小与乱序偏移、负零、两种 signaling NaN 和部分重叠写入。
2. `test-phone-core.ps1` 在 WP7Smoke 重建前后各跑一次。重建后的原始 Core SHA256 为 `09DFEAA9A5862057B705BBD33EC824E3D06F41FD004B6FBCB3ED72954732336D`。两轮 .NET 10 与两种位数的 CLR 2 换绑结果均为 `20EB9B52F3665075AEEDBF5250420B6C7F2F4FA5DADF64B1491B2B66D872EB72`，八种纹理的 2,308 字节 RGBA 仍为 `CCA35AF1BB944DED74FCF3851AAB26A871B7A9B18D6040671BEEA036E17B67D6`。23 个拒绝用例通过。Core 的 PEVerify 元数据警告 0x801312A0 仍在。
3. 包构建及 MSBuild 缓存切换、phone-records、scalar-records 和 16 组回归全部通过。默认 net35 x86、x64、netstandard2.0、2.1 以及普通 XAP 换绑后的 CLR 2 x86、x64 第一关双人完整输入回放同 .NET 10 一致，2,660 帧，校验值 239D3D68，输出 SHA256 为 `9D52670FE9230D65539E2599705D716908CF6889DCFB27DDB8A921FA55EBC8A2`。手机换绑双人回放首次并行运行时，x86 输出在第 1,402 帧中断，无明确错误。单独重跑 x86 正常退出并通过完整哈希校验，首次中断原因未确认。
4. 分别用这些目标、.NET 10 和 Full.xap 换绑后的 CLR 2 x86、x64 跑 `Replay 180 15 1`。15 条赛道各 180 帧，合计 2,700 帧校验和与 286 条绘制统计。七份输出 SHA256 均为 `7529B50005CC5A6F3DA238BE6591D1FE10FEEBEC07EB36CE0880E820FC68021F`。手机库的默认 ResourceManager 构造函数要求平台提供安装资源流。桌面测试宿主用 File.OpenRead 打开 XAP 解包目录里的原始目录和资源包，通过 ResourceManager 和 TrackContent.Load 读取。仅替换宿主的加载入口。

### WP7.1 与 WPR 0.2.21

- WP7Smoke 通过 9 个程序集的 SDK 校验。完整配置下，普通包和回放包各 16 个程序集，诊断包 17 个。WindEngine 750 组全部通过转换检查，仍按配置移除 9 个地址相关成员。Flipside.Client、Game、Network 没有成员裁剪。联网未测。
- Full.xap 和 FullRace.xap 分别在桌面换绑 14 个非 XNA 库，标题 121 帧、53,645 条绘制命令的差异仅在透明度，x86 最大约 1.19e-7，x64 最大约 1.49e-8。未逐像素对照整屏。普通包只做 SDK 和桌面换绑验证。
- WPR 在两个隔离进程中分别安装 FullScalar.xap 和 FullRace.xap。核验安装改写前全部 DLL 及五份原始资源。诊断包启动时实跑 19 项缓存、数值视图、三字节结构体、混合字段、跨程序集顶点和八种纹理解码，对照 .NET 10 通过。随后 FlipsideApp 打开两个目录并在第 240 帧退出。
- 回放包从窗口点击 PLAY、单人和第一关，比赛期间由宿主按当前帧提供键盘状态。看到 LEVEL COMPLETE、3/3、1ST，记录 1,979 逻辑帧、1,354 分。选择 END GAME 后回到标题，通过返回键退出，日志为 `exit 3383`。63 字节隔离存档 v2 已解锁第二关，最佳 1,819 帧。没有手动驾驶和读档复测。
- WPR 在两次安装中均重排了 WindEngine 102 个方法内的 175 个代码块。两次退出均报告加载上下文在 12 次 GC 后未卸载，已关闭各自进程。未验证同进程重复加载、WP7 真机或微软模拟器。

本机 `out/full20` 保存构建、测试和桌面日志。另见 `out/wpr20/Verify.ps1`、`VerifyRace.ps1`、`Short.ps1` 和 `CheckDual.ps1`。XAP、游戏专用测试脚本和隔离存档不加入通用工具仓库。

## 2026-12-15 可写字节结构体与纹理解码

本地包 `ILBackport.Build 0.1.0-preview.19` 的版本提交为 `3372dac`，SHA256 为 `32D1B80BDED2FF765BCC612539230F1DDC29CBF6DF3A699AF29CE379D7BB3068`。WindEngine 独立实验工作树 `19d5f425` 只更新测试包引用和说明。仍使用 Flipside `13f9320` 的归档输入。没有发布包或推送。

### 支持范围

- `c9ea645` 允许在严格托管模式下用 `ManagedPackedRecords` 声明同一程序集内的定长字节结构体。必须为非泛型顺序布局，含 1 至 64 个连续可写 byte 字段，无填充、显式字段封送和静态构造函数。生成的显式接口 `ILBackport.IPackedRecord` 可通过反射看到。字段布局和原有可见性不变。
- 数组和任意起始字节偏移可双向共享，支持整项及字段写入、局部字段引用、跨原始元素访问和重叠复制。右侧条件表达式可在已经取址后分支，要求汇合的每条路径都带着同一个地址且栈深一致。对混合地址、返回字段引用、未支持的布局等情形拒绝转换。产生和消费视图的代码仍需通过 `ManagedPrimitiveViews` 显式选择。混合宽度字段、任意泛型结构体和跨程序集可写投影没有自动覆盖。
- `2864013` 在完整手机配置中将 Rgba8 纳入转换。TextureDecoder 的 PVRTC 目标和 PixelBlock 的字节读取都直接操作原存储，移除了这两处临时整图或整块的转换配置。只读标量快照和其他按需复制仍各自保留。

### 字节验证

1. `test-primitive-views.ps1` 在 .NET 10.0.16、托管 net35 的 CLR 2.0.50727.9188 x86 和 x64 对照。三字节结构体含一个私有字段，结果均为 `AA-07-07-0E-0F-10-11-12-13-07-BB-CC`。转换库通过 PEVerify。
2. `test-phone-core.ps1 -Core <WindEngine.dll>` 经实际 TextureDecoder.Decode 对照四种 PVRTC1、两种 PVRTC2、BC1 和 BC3，包含最小块、非零偏移、裁边和强制不透明分支。三端的 2,308 字节 RGBA 输出 SHA256 均为 `CCA35AF1BB944DED74FCF3851AAB26A871B7A9B18D6040671BEEA036E17B67D6`。其余内容输出 SHA256 均为 `DEA94E46BED2CB96E92926FCF34A7AC22D1279137A6164B9E87E6E24B2C9580E`。WP7Smoke 重建 Core 后再次通过，19 个拒绝用例通过。Core 仍有既有 PEVerify 元数据警告 0x801312A0。
3. `test-package.ps1`、`test-phone-records.ps1`、`test-scalar-records.ps1` 和 16 组回归通过。`test-native-game.ps1` 第一关逻辑回放在默认 net35 x86、x64 和 netstandard2.0、2.1 的 SHA256 均为 `9D52670FE9230D65539E2599705D716908CF6889DCFB27DDB8A921FA55EBC8A2`。

### 256×256 解码测量

`178eaf2` 提供 `measure-phone-textures.ps1 -Baseline <旧版证据目录> -Current <新版证据目录>`。两个参数均为 test-phone-core 的输出目录，要求原始 Core 哈希相同。先预热 5 次，再各测 5 组，每组连续解码 10 次。输入和输出缓冲区复用，计时结束后对所有样本验证输出 SHA256。表中为最后一轮各组单次均值的中位数。

| 格式 | CLR 2 x86 旧版 → 新版 | CLR 2 x64 旧版 → 新版 | .NET 10 加载换绑 DLL 后每次线程分配 |
| --- | ---: | ---: | ---: |
| PVRTC1 4bpp | 14.423 → 13.209 ms | 11.187 → 8.664 ms | 262,296 → 0 B |
| BC1 | 2.918 → 2.657 ms | 1.903 → 1.849 ms | 786,520 → 295,000 B |

时间受机器负载影响，早一轮 x86 旧版 PVRTC 达到 32.296 ms，x64 BC1 则为 1.925 → 1.936 ms。BC1 的 x64 耗时接近，不能据此断定稳定提速。分配只覆盖预热后的调用线程，使用 GC.GetAllocatedBytesForCurrentThread，未测 CLR 2 或手机的驻留、峰值、显存和整局分配。

### WP7.1 与 WPR 0.2.21

WP7Smoke 的 9 个程序集、完整包与回放包各 16 个程序集、诊断包 17 个程序集通过 SDK 检查。完整配置保留 Core 750 组并继续移除 9 项地址相关实现，游戏、客户端和网络程序集没有裁剪或抛错占位。两种游戏包的桌面换绑均对照标题 121 帧、53,645 条绘制命令，仅出现透明度舍入差异，x86 最大约 1.19e-7，x64 最大约 1.49e-8。没有对比整屏像素。

- 诊断包 FullScalar.xap 启动时显式执行 19 项缓存检查、数值视图、三字节记录和八组真实解码。逐字节对比 .NET 10 输出通过。随后原版 FlipsideApp 打开两个目录，在第 240 帧退出。诊断入口有额外的 AppManifest.xaml。
- 回放包 FullRace.xap 在新隔离进程内运行。WPR 从程序集推断 XNA 入口。通过窗口点击 PLAY、单人和第一关，比赛阶段只提供按键轨迹。三圈第一名，1,979 逻辑帧，1,354 分。结算后选择 END GAME，回到标题后使用返回键退出。应用记录 `exit 3648`。隔离存档 v2 共 63 字节，已解锁第二关，最佳 1,819 帧，哈希与上版相同。已核验 WPR 改写前 16 个 DLL 和五份原版资源。未重开存档或手动驾驶。
- 两个进程仍报告加载上下文在 12 次 GC 后未卸载，均已关闭。普通包只做 SDK 检查和桌面换绑。未验证同一进程内重复启动、WP7 真机、微软模拟器或联网。

本机 `out/full19` 存放构建、对照和测量日志。`out/wpr19/Verify.ps1` 和 `out/wpr19/VerifyRace.ps1` 可复核两次隔离运行。游戏专用脚本、存档和 XAP 未加入通用工具仓库。

## 2026-12-15 可写数值视图与图片读取

本地包 `ILBackport.Build 0.1.0-preview.18` 的版本提交为 `3491921`，SHA256 为 `06F50F51C619D873FEC49492FB3A3E491F25BBE474C11CE1BFBA3C3BE719A14B`。WindEngine 实验工作树提交 `4571b95f` 只改包引用和说明。使用 Flipside `13f9320` 的归档构建。未发布。

### 共享数组与边界

- `16c1b53` 在严格托管模式下支持显式选择 `ManagedPrimitiveViews`，把数值数组上的 AsBytes 和 Cast 转成共享视图。普通数组用元素下标，跨类型视图用绝对字节偏移，切片不会复制整个缓冲区。读写元素时按线程和类型复用单元素数组，保留原生字节序。地址计算和越界检查在赋值右侧执行前完成。
- 生成视图和使用下标的方法都要纳入配置。支持十种固定宽度整数和浮点类型。分析直接读写、栈上复制和单一定义的引用局部变量。无法证明的引用返回、传给其他方法的元素引用、跨控制流合并的地址以及结构体投影会被拒绝。外部回调仍须单独审查，未经转换的代码尝试从异类型视图取真实引用或类型数组会抛异常。没有承诺并发原子性。
- `1d58086` 将完整手机配置中的 AssetImage.Read 和 PixelConverter 两种数值投影改为共享视图。TextureDecoder 中 PVRTC 的 byte 到 Rgba8 转换仍显式使用 WriteBackCasts，正常返回时才写回。只读单值结构体快照仍有其独立的适用范围。

### 对照

- `test-primitive-views.ps1` 在 .NET 10.0.16、独立安全模式 net35 的 CLR 2.0.50727.9188 x86 和 x64 得到相同的 `64-44-98-BA-DC-FE-EE-98-00-00-C0-BF`，转换库通过 PEVerify。覆盖回调内双向写入、异常后的已写部分、先检查下标再执行右侧、未对齐的跨元素写入、跨 GC 的局部引用、重叠和反向拷贝、流读写、二进制读写、浮点重解释和转回原数组。
- `test-phone-core.ps1 -Core <WindEngine.dll>` 对照 .NET 10 与手机 DLL 桌面换绑后的 CLR 2 x86、x64。12 个程序集通过 SDK 检查。三端合并输出 SHA256 均为 `833FD6F671C96BD7D9FA6CBA94AA4CDA42CFB9E51715DF755392A0DDADEE1EB6`。WP7Smoke 重建 Core 后复跑，输出一致。21 组缓存与 15 个拒绝用例通过。Core 的 PEVerify 仍有既有元数据警告 0x801312A0。
- 图片测试仅绑定 AssetImage 的读取回调，未创建设备。经 PreparedTexture.ReadPixels 读取带行距的两行图像，第二行只取一个像素。RGB565 得到 `FF-00-00-FF-00-FF-00-FF-00-00-FF-FF`，BGRA 得到 `03-02-01-04-07-06-05-08-0B-0A-09-0C`。回调抛异常后整数数组仍保留 `0x007A7A05`。PrepareLayout 的 RGB565 转 BGR565 和 RGBA8888 均验证了原地与另分配两种路径。
- `test-package.ps1`、`test-phone-records.ps1`、`test-scalar-records.ps1` 及其余 16 组回归通过。`test-native-game.ps1` 的第一关回放在 net35 默认模式 x86、x64 和 netstandard2.0、2.1 的 SHA256 均为 `9D52670FE9230D65539E2599705D716908CF6889DCFB27DDB8A921FA55EBC8A2`。此回放只用游戏逻辑和所需的 Core 子集。

### WP7.1 与 WPR 0.2.21

WP7Smoke 有 9 个程序集。完整游戏包和输入回放包各 16 个，诊断包 17 个，均经 SDK 引用检查。完整手机配置保留 Core 的 750 个顶层类型组，移除原有 9 项地址相关实现。游戏、网络、客户端的三个程序集没有裁剪方法或抛错占位。两份游戏包的标题各对照了 121 帧和 53,645 条绘制命令，仅有透明度舍入差异，x86 最大约 1.19e-7，x64 最大约 1.49e-8。没有对比整屏像素。

诊断包 FullScalar.xap 的 SHA256 为 `46F56676786ED59CFA9DF7A98064C500D9CF4D87CF0417C56213B706DCDC08A2`。另提供 AppManifest.xaml 供 WPR 读取入口。使用隔离存储运行，启动前的 19 项缓存和数值视图测试与 .NET 10 一致。随后进入原版 FlipsideApp，打开两份目录并按设定在第 240 帧退出。数值视图由诊断代码显式触发，图片测试在桌面单独执行。

回放包 FullRace.xap 的 SHA256 为 `C11E3B6D52D1E9C9CB18C4CF7BD7D570041EFAFD29A5AEB5088DB845C92BA9B8`。另起 WPR 进程，使用新的隔离目录。该包只有 AppManifest.xml，WPR 根据程序集推断 XNA 入口 Flipside.Phone.PhoneGame。安装记录、重写前的 16 个 DLL 和五项原版资源哈希相符。窗口点击 PLAY、单人、第一关，比赛期间仅向键盘快照提供 TrackOne 输入。结算为三圈第一名，1,979 逻辑帧，1,354 分。点击 END GAME 回到标题，再次进入选关，原来锁定的第二关已经解锁。退回标题并使用返回键，应用记录 `exit 4815`。隔离存档为 v2，63 字节，已解锁两关，最佳成绩 1,819 帧，SHA256 为 `A47185E725785FD0E05909935C92ABBEBC365E0825DFCAC67405DE8F24BE8C9F`。这轮没有重开存档或手动驾驶。

两个进程都在退出游戏后报告加载上下文经过 12 轮 GC 仍未卸载，均已关闭。WPR 会改写手机程序集，本轮未验证同一进程内再次启动、WP7 真机、微软模拟器或联网。普通包 Full.xap 的 SHA256 为 `778AED54EB504780C237EF696F6E259A20C50758256CC468E9211DE21795DFDF`，只做了打包、SDK 检查和桌面换绑。

本机保留的报告在 `out/full18` 和 `out/wpr18`，可运行 `pwsh ./out/wpr18/Verify.ps1` 及 `pwsh ./out/wpr18/VerifyRace.ps1` 复核。游戏专用输入、脚本和产物未加入通用工具仓库。

## 2026-12-15 泛型结构体的填充与数值联合体

本地 `ILBackport.Build 0.1.0-preview.17` 版本提交为 `7981840`，包 SHA256 为 `6560B8E5C9ACF70585143FBAEDE28C04FB412BE838CEA1A1123BDAC5E3B56677`。独立 WindEngine 工作树 `d648435b` 只更新实验版构建引用和说明。游戏输入为 Flipside `13f9320` 的归档构建。

### 语义和限制

- `9acee03` 对具有不同填充的闭合泛型结构体分别生成确定布局。测试的 Packet 在 byte、int、long、嵌套 Padded 四种实例下分别占 3、12、24 和 16 字节。第一种保留泛型类型，后三种生成独立类型。对照了构造、只读属性、字段更新、数组、嵌套和泛型转发。修改第 1 和 11 字节后，三端均得到 `A1-55-00-00-78-56-34-12-FE-00-00-AB`，缓存仅在位模式变化时报告更新。
- `c900b81` 支持源程序中已有的整数、浮点显式重叠字段。对相同偏移优先读取整数，部分覆盖时只追加尚未复制的字节。验证 NaN 和整数字段别名、部分覆盖的尾字节以及反向写入浮点字段。未生成新的重叠字段。
- 上述转换仅用于已验证的只读单值快照。带填充的泛型实例须为本地顺序布局数据类型。检查报告中的 `ScalarSpecializations`，受影响的公开签名和反射类型标识会改变。外部代码须按新签名编译。静态状态、无法闭合的模板用法和专用化后的重载冲突会被拒绝。嵌套结构、枚举、布尔或字符参与的字段重叠仍不支持。可写视图和任意未知类型的字节别名不在验证范围内。

### 验收

- `test-package.ps1` 和 `test-scalar-records.ps1` 通过。以 safe net35 运行独立记录库和消费端，验证跨程序集转发、不同布局、别名与拒绝路径。CLR 2.0.50727.9188 的 x86、x64 进程均通过。
- `test-phone-core.ps1 -Core <WindEngine.dll>` 将原版 RenderConstantCache 和 .NET 10 调用者分别降级。12 个程序集通过 SDK 引用检查。21 组缓存内容和 Markdown 合并输出的 SHA256 在 .NET 10.0.16 和 CLR 2 两种位宽上均为 `256851DA576EFDF45D6D82A6A57F1715CFA8D9DF75DCC38F219CEC9BD757CECD`。11 个拒绝用例通过。PEVerify 没有 IL 错误，Core 仍有原来的 0x801312A0 元数据警告。
- `test-phone-records.ps1` 与 16 组回归通过。四组在 nupkg 生成前启动，缺包失败，随后仅重跑这四组并逐项核验。独立 `test-native-game.ps1` 回放第一关，在 net35 x86/x64、netstandard2.0/2.1 得到相同的 `9D52670FE9230D65539E2599705D716908CF6889DCFB27DDB8A921FA55EBC8A2`。
- WP7Smoke 的 9 个程序集以及普通包、回放包各 16 个程序集通过 WP7.1 SDK 检查。完整 Core 仍为 750 组，9 项原有内部地址实现移除。三个游戏程序集均无省略或抛错占位。两份游戏包的可移植程序集在 CLR 2 换绑后对照标题 121 帧、53,645 条绘制命令。只有透明度舍入差异，x86 最大约 1.19e-7，x64 最大约 1.49e-8。未做像素对照。

### WPR 0.2.21

原版 Flipside 的 XNA 渲染路径没有直接触发新增的泛型布局。另编译诊断包，在进入游戏前使用降级后的测试调用者和原版 RenderConstantCache，把实际缓存和 .NET 10 基线逐项比对。两项需要通过反射改写私有填充字段的用例只在桌面测试。余下 19 组在以下两个隔离进程中均通过，随后原版 FlipsideApp 打开两份目录、启动中文界面并按设定运行 240 帧退出。

- FullScalar.xap 的 SHA256 为 `B50275F4B49DC82A53FF0F448EDDADF8AEBBF42F9A7260C0CCD910697E77B7EC`。安装时 WPR 对 AppManifest.xml 报告缺少 AppManifest.xaml 并推断 XNA 入口。
- FullDeclared.xap 的 SHA256 为 `C94D0180B65B86A735B3E33A29B589777B83962118C370FC97AFB3DE94DECC44`。保留原有 50 个文件的字节，仅加一份与 AppManifest.xml 相同的 AppManifest.xaml。入口声明为 Flipside.WP7 的 Flipside.Phone.PhoneGame，安装日志不再报告清单缺失或推断入口。两包均核对安装哈希、WPR 改写前的 17 个 DLL 和 5 份原版目录与资源包。

WPR 仍会重排 Core 的 102 个方法中的 175 个代码块，两次退出均报告 12 轮后仍未卸载加载上下文。未复测同一进程内第二次启动的触摸问题。普通版和回放版做了 SDK 验证和桌面换绑，本轮未在 WPR 重新跑完比赛。未测试 WP7 真机、微软模拟器或网络。

## 2026-12-15 托管泛型单值快照与 WP7.1 实测

本地 `ILBackport.Build 0.1.0-preview.16` 来自 `07d5863`，转换器实现为 `ac11761`。包 SHA256 为 `A909D18391B4A6A6D8791B9AA7265C6D302F37B3C2DBDCFBC2E208FE91977DA3`。独立 WindEngine 工作树 `bb034eed` 仅调整实验包版本和说明。使用 Flipside `13f9320` 的归档输入。WindEngine 主分支和 Flipside 仓库未写入。

### 转换范围

对 `ManagedScalarSnapshots` 中已验证的同步单值读取，转换器从泛型调用追溯具体类型，在所属结构体内生成写入方法。可读私有字段、嵌套结构、枚举和无重叠的显式布局。非泛型结构体采用固定偏移，用私有非序列化字段保存实际填充。这会改变反射可见的字段及布局元数据，默认相等性、散列和按字段序列化可能受影响。闭合泛型结构体要求值类型约束和无空隙的顺序布局。转换报告的 `GeneratedScalarRecords` 给出生成列表。

直接用 CLR 2 顺序排布嵌套测试数据时，现代 128 字节数据在 x86 和 x64 上分别占 132、144 字节。按源布局写入无重叠的明确偏移后，两端均为 128 字节。已知的重叠联合体、原生地址、自动布局、引用字段和有填充的泛型结构体均在转换时拒绝。无法静态发现的外部类型可以在定义库中配置 `ManagedScalarRecords`，或由直接面向旧版编译的调用方显式实现 `IScalarSnapshot`。缺少支持的运行时类型抛出 NotSupportedException。快照会分配字节数组，不能用作可写别名。

### 可复测检查

- `pwsh ./test-package.ps1` 通过本地打包、MSBuild 原生与托管切换、现代输出完整性和 CLR 2 消费测试。`pwsh ./test-scalar-records.ps1` 分开转换定义库和调用者，在 safe net35 上检查跨程序集泛型转发、嵌套私有字段改变、未导出写入方法时的构建失败。PEVerify、CLR 2.0.50727.9188 x86 和 x64 全部通过。
- `pwsh ./test-phone-core.ps1 -Core <WindEngine.dll>` 把 .NET 10 调用者和引擎均转换为手机程序集。12 个程序集通过 SDK 引用检查。五种结构体生成写入方法。与 .NET 10.0.16 对照实际 RenderConstantCache 的 11 组内容，包括非零填充、Pack=1、显式布局、嵌套泛型、负零和 NaN 载荷。两种位宽的 CLR 2 换绑结果连同 Markdown 输出 SHA256 均为 `6358CFB00A147A6B3CF196AEC5B48DA1484F81990EAEC35B2C6986D8729A5840`。PEVerify 未报告 IL 错误，Core 原有 0x801312A0 元数据警告仍在。八个负例通过。
- `pwsh ./test-phone-records.ps1` 以及 16 组既有回归均通过。独立运行 `test-native-game.ps1` 第一关，net35 x86/x64、netstandard2.0/2.1 回放 SHA256 均为 `9D52670FE9230D65539E2599705D716908CF6889DCFB27DDB8A921FA55EBC8A2`。
- WP7Smoke 的 9 个程序集通过 SDK 检查。全量 Core 配置保留 750 组及原有的 9 项内部地址实现移除。普通版和回放版各 16 个程序集，三份 Flipside DLL 均无方法裁剪或抛错替身。两包各取 14 个可移植程序集换绑，两种位宽对照 121 帧、53,645 条标题绘制命令。仅透明度舍入不同，x86 最大约 1.19e-7，x64 最大约 1.49e-8。未对照像素。

### WPR 0.2.21

游戏 XNA 路径没有自行触发新记录写入方法。额外诊断包在 LoadContent 调用降级后的 ScalarCache 和原版 RenderConstantCache，随后用 UpdateBytes 比对 .NET 10 产生的十组预期数据。十组全部相同。非零填充用例依赖测试端的私有反射，仅在 CLR 2 上对照。随后启动 Flipside.Client.FlipsideApp、打开两个目录和原版资源，按设定在第 240 帧退出。已核对安装哈希、重写前的 17 个 DLL 和五项资源。诊断包与普通包之间的 15 个共用 DLL 哈希相同。

普通包 Full.xap、带输入回放的 FullRace.xap 和增加单值测试的 FullScalar.xap 的 SHA256 依次为 `CD2A09772935165893AAFDD1CE5BF8DC6FBB5B1F1C3D1FF5919D9E5CF5A6B46C`、`DD240CDDF737AC1E8F2ECB11B0DABD1CA96EB5FA0C41119522E162FEB2FE45BD`、`A0E40421A4449021825734CE91D3CA3A4FCC201AC68E3BC8F719324E7FA05F8D`。

回放包在隔离存档下通过标题、单人和第一关入口。比赛中仅提供 TrackOne 轨迹的方向和跳跃键。三圈第一名，1,979 逻辑帧，1,354 分。点击结束返回标题并退出。核对重写前 16 个 DLL 和五份资源。63 字节 v2 存档的第二关已解锁，最佳 1,819 帧，SHA256 为 `A47185E725785FD0E05909935C92ABBEBC365E0825DFCAC67405DE8F24BE8C9F`。

WPR 退出游戏时报告加载上下文在 12 次尝试后仍未卸载。同一进程再次启动回放包后，标题画面和音频继续，应用日志没有收到新的触摸事件，返回键也未能正常退出。停止了该隔离测试进程。另起进程和隔离目录，载入相同的 XAP 和逐字节相同的存档副本。触摸正常，选关画面显示第一、二关已解锁，返回标题后正常退出，存档哈希不变。尚未确定同进程输入异常的原因。

WPR 在运行前重写了程序集，包括重排 Core 的 102 个方法中的 175 个代码块。本次仅回放包与单值诊断包在 WPR 内运行，普通包做了 SDK 和桌面换绑验证。没有测试手机、官方模拟器、联网或真机内存预算。

## 2026-12-15 WP7.1 Core 全程序集转换与 Flipside 离线验证

ILBackport `5ebeefb` 对应的本地 `0.1.0-preview.15` 包 SHA256 为 `CE7A4AF185077F1388F514DB3CB495FD625EC96A6636AFD3D83C18F2889F70C0`。使用 WindEngine 独立工作树 `6d8e6c1e` 的 XNA 源文件和 Flipside `13f9320` 归档构建的 .NET 10 客户端、游戏、网络程序集。Core 输入来自启用 WindEngineWP7 的现代构建。先用上次审计的同一份输入复现 16 组直接阻塞和 430 组传递阻塞，再用新配置和转换器复测，最后重建 Core 再测。

### 覆盖情况

`profiles/engine-full.wp7.json` 不指定 MethodRoots、Include、Exclude、OmitMembers 或 RejectBodies，不启用 CompatibleOnly、DropResources 或 unsafe。原始 750 组全部通过依赖检查。Core 产出 13,195 个方法，转换后 CLR 2 可枚举 1,434 个类型，另有模块元数据类型。Markdig 1.6.0 net462 的 355 组、NLayer 3.0 net8.0 的 22 组和三个游戏程序集均无省略或抛错占位。单独的 WP7Smoke 仍采用小型配置。

Core 报告明确列出 9 项因转换而移除的内部实现。数组代替私有 BufferHandle，两个内存管理器各移除 Pin 和 Unpin。重写调用点后移除 AsReadOnlySpan、PinReadOnly、Alloc、Free。测试逐项核对名称，禁止其他省略。两个原先接收任意 byte 引用的读写方法改为带长度边界的 Span 或 ReadOnlySpan 加计数。外部代码须按新签名重新编译。渲染常量的通用单值快照支持数值基元、布尔值、字符、Vector2/3/4 与 Matrix4x4。未知结构布局显式拒绝，需要调用方提供确切的字节视图。任意对象布局和原生指针语义没有保证。

可编辑 JSON 节点使用可选 PhoneJson，手机端仍有 PNG、Zstd 和字体解码适配。没有将全部 System.Text.Json、StbImageSharp 或 StbTrueTypeSharp 转为手机安全代码。Markdig 采用不带签名的转换副本。链接主机格式化只支持 ASCII、常见预组合 Latin-1 字母及基本汉字，其他输入可能进入渲染器的无效主机回退。WP7 文件句柄使用同步模式，异步操作通过工作队列执行，仍受沙箱权限限制。

### 实测

- 以包内工具执行 `pwsh ./test-phone-core.ps1 -Core <WindEngine.dll>`。核验 11 个程序集的 WP7 SDK 引用。将副本换绑到 CLR 2.0.50727.9188，在 x86 和 x64 上读取所有 Core 和 Markdig 类型，执行原版 UserDataRegistry 失败回滚、字节窗口越界、正负零和矩阵缓存、NaN、Markdown 表格与标题、国际化域名及补充平面字符转义。文档测试输出与 .NET 10.0.16 逐字节一致。PEVerify 未报 IL 错误，Core 有一条 0x801312A0 元数据警告，指向 IMultisampleRenderTargetDriver.SampleCount 接口常量。还验证了三种拒绝路径。
- 两份 XAP 均由临时手机壳加载原版 FlipsideApp 和 UserDataRegistry。WPR 0.2.21 使用隔离存档，安装记录、重写前的 16 个 DLL 和 5 份原版资源哈希一致。两份包各取 14 个非 XNA 程序集换绑，对照 121 帧的 53,645 条标题绘制命令。仅透明度有舍入差异，x64 最大 1.49e-8，x86 最大 1.19e-7。未做逐像素对照。
- 普通版 `Full.xap` 的 SHA256 为 `5E19BE0D62694215E90EEAB64324B25DBF86DFD049AEA3CEB03C7DF0C810A4CD`。zh-CN 设置保存和还原，单人选关、第一关、暂停、结束并回到标题，2,663 帧退出。没有在普通包手动跑完三圈。
- 诊断版 `FullRace.xap` 的 SHA256 为 `15BDC6E8BDA2F804541C8F1A1E5C2042988945EF253B5E934F6117D8004775AB`。从游戏菜单启动第一关。比赛中仅按 TrackOne 输入轨迹提供左、右、上键，仅读取界面和比赛进度，不写入赛果。三圈第一名，逻辑帧 1,979，1,354 分。63 字节 v2 存档记录最佳 1,819 帧。返回标题并退出，重启后单人选关页面显示第一关和第二关均可选。
- 另外 16 组回归通过。使用独立配置的 net35 x86/x64、netstandard2.0/2.1 的第一关回放哈希均为 `9D52670FE9230D65539E2599705D716908CF6889DCFB27DDB8A921FA55EBC8A2`。普通包与诊断包均有非静音音频队列数据，未录制实际设备输出。

WPR 会改写程序集，本次它重排了 Core 中 102 个方法的 175 个代码块。SDK 引用验证、CLR 2 换绑和 WPR 桌面运行分别成立。未运行 WP7 真机或官方模拟器，未验证手机内存预算、全部引擎功能或联网比赛。

## 2026-12-15 完整 Flipside.Client 离线入口与 WP7.1 XNA

使用本地 ILBackport `ea3ff33` 的 `ILBackport.Build 0.1.0-preview.14`，包 SHA256 为 `E8A4AA6040F8C20D3A15561AED7B30B2B3E64E5011AC391D855C97A25E864FD8`。WindEngine 在独立工作树 `1deaf210`，游戏输入来自 Flipside `13f9320` 的归档构建。客户端、游戏逻辑、网络三个现代程序集均未使用成员筛选。三份报告的直接阻塞、传递阻塞、OmittedMembers 和 RejectBodies 均为零，AllowUnsafe 为 false。输出分别为 847、2,280 和 107 个方法。Game 包含自动生成的资源访问器。

普通包和诊断包都由临时 XNA 宿主创建原版 `Flipside.Client.FlipsideApp`，通过 `AppHostServices` 接入 XNA 驱动、触摸、独立存储与资源流。主菜单、设置和比赛由原客户端负责。每份 XAP 中的 15 个程序集通过 WP7.1 SDK 引用检查。两份均使用 WPR 0.2.21 离线运行，安装记录的 SHA256、WPR 改写前的 15 个 DLL、原始的两份目录与三个数据包均已逐项核对。

| 本地测试包 | SHA256 | 结果 |
|---|---|---|
| Full.xap | `6943B11B5722F77EF475B6E08B12F5ACBCAE604B8A6C7271BA99F6BD2DDF43B5` | 系统语言 zh-CN，图文混排菜单，中文设置项切换、保存和还原，单人第一关，暂停，结束，返回标题。共 3,808 个宿主帧。 |
| FullRace.xap | `0204CC4163BB726A4577F3CB8383539F5438EB72CEF609BA345C652977267829` | 经过片头、标题、模式和单人选关。比赛中按 TrackOne 轨迹给宿主提供按键。第 1,979 个逻辑帧正常结算，第一名，1,354 分，返回标题。63 字节 v2 存档记录第一关 1,819 帧及第二关已解锁。 |

诊断宿主指定英文，用反射读取当前界面和比赛进度，仅向正常输入接口提供左、右、上键。普通包无这段诊断逻辑。XNA 动态音频的两个队列均收到非静音数据，未录制系统输出。没有测试联网。WPR 会改写程序集，结果只代表桌面兼容层。没有跑官方模拟器或手机，也未确认设备内存预算。

两份 XAP 各取 13 个非 XNA 程序集的副本换绑 CLR 2.0.50727.9188，和 .NET 10.0.16 比对。使用包内原始资源，TitleOpening 解码、生成式 JSON 契约往返和像素行别名检查通过。121 帧共 53,645 条绘制命令，仅透明度有舍入差异。x64 有 49 处，最大约 1.49e-8。x86 有 2,700 处，最大约 1.19e-7。此项没有比较最终像素。另行对诊断包换绑副本做 PEVerify，三个游戏程序集通过，WindEngine 在接口常量 SampleCount 上有一条元数据警告 0x801312A0。

范围限于 Flipside 及其所需的引擎代码。Core 从 864 个入口选择 8,860 个方法，转换后有 8,936 个方法。去掉入口筛选，以同一份 WP7 Core 和依赖做全量审计，750 组中 16 组直接阻塞，430 组受依赖影响。涉及通用原生内存与引用、文件系统、JSON 节点、线程优先级、Markdown 等。手机包使用受限的 PhoneJson、PNG 和 Zstd 适配，不能据此推断任意 System.Text.Json 程序或整个引擎均已支持。

## 2026-12-15 Flipside WP7.1 XNA 在 WPR 0.2.21 上的验证

使用 ILBackport `975f54d` 对应的本地 preview.12、WindEngine 独立工作树 `03bec466`、Flipside `13f9320` 的临时源文件副本。正常发布配置未修改。将已有的普通 XAP 构建和回放构建脚本指向工作树，通过当前构建进程的 `CustomAfterMicrosoftCommonTargets` 选择本地包。三个包均使用 WP7.1 SDK 引用检查 10 个程序集，在各自全新的离线 AppContainer 中启动 WPR 0.2.21，导入后选择普通 Play。Flipside.Game 经过降级，Flipside.WP7 是手机 XNA 壳。手机 Core 仍使用受限配置。桌面 Flipside.Client 没有装入手机包。

| 包 | SHA256 | 验收 |
|---|---|---|
| Flipside | `687E52CEF21BD66432A9E63432C8E331B55824E66F94E7DBCB71312946817A64` | 普通版经两段片头、图文混排标题、中文设置、触屏布局、模式、单人选关进入第一关。改变摇杆大小至 110%，切换固定位置，记录右、左、跳跃、暂停与恢复，从菜单结束比赛并退出。该次没有跑完三圈。 |
| Flipside-Replay | `4C04DBD04F1976B6022070C123FDBC70514EB39CD4EEC960B23B98ED5C3E7399` | 经菜单手动进入第一关，比赛中由已有的 TrackOne 输入序列驱动。第 1979 个逻辑时点进入正常结算，第一名，存档记录 1819 帧，解锁第二关，Back 返回标题并退出。 |
| Flipside-Capture | `63BD8A10EE9CFA246DA64BCFE1BC6FA7D4308A2E9F0BEF286DAE5B2ACA26E08C` | 单独诊断版在回放壳的 EndDraw 中读回 XNA 后缓冲区和离屏目标。9 组图像涵盖标题、设置、模式、选关、四个比赛时点和结算。结算第一名，1354 分。两次回放的 17 个比赛与结算检查点按 tick、滚动位置、圈数和排名逐项相同，63 字节存档也相同。 |

所有包均通过原项目的 Test-WprResult.ps1 检查 XAP 哈希、10 个原始 DLL 和安装资源。跨包仅 Flipside.WP7.dll 在 DLL 及资源中不同，9 个依赖和 5 个资源文件相同。普通版另通过 CheckFonts、CheckTouchLayout 和默认输入检查。Test-Content.ps1 在桌面加载手机程序集，对照 1,054 项游戏内容、65 项引擎内容，检查五项字宽和本地化。WPR 本身运行时会重写程序集。

Windows 窗口抓图在普通版看到标题和中文设置后停在布局页，另两次游戏窗口抓图为黑色。同期游戏继续处理输入并更新。单独诊断版在提交前调用 GraphicsDevice.GetBackBufferData 得到正常的 800×480 图像，结算 PNG SHA256 为 `2B1B0AF0C4AD43C4216095CBA175C6F9946B2D5408F3C5BCE60DEF3A15444055`。未确定是 Windows 捕获还是最终显示环节异常，不能由读回结果推断窗口持续可见。WPR 在退出游戏后报告加载上下文卸载失败，各轮均完全退出 WPR。未实测微软官方模拟器和手机硬件。

本机证据在 `out/wpr12`。可用 `pwsh ./out/wpr12/Verify.ps1` 复核，`results.log` 保存结果，`evidence` 包含各次运行记录与独立存档，`frames` 包含 XNA 读回图。诊断壳和测试脚本仅存于该临时目录。

## 2026-12-15 同步借用自动分析，preview.12

ILBackport 实验分支 `codex/intrinsic-lowering` 上的 `fb28e26` 加入分析和用例，`317c890` 启用桌面配置，`abb43ef` 扩充纹理对照。WindEngine 独立工作树 `codex/ilbackport-simd` 提交 `03bec466` 仅涉及 Windows.Legacy 的两个配置文件和说明。Flipside 为未改动的 `13f9320`。以下命令从 ILBackport 运行，`$tree` 指向独立工作树。

~~~powershell
pwsh ./test-package.ps1
pwsh ./test-inline-borrows.ps1
pwsh ./test-span-returns.ps1
Copy-Item ./out/feed/ILBackport.Build.0.1.0-preview.12.nupkg "$tree/artifacts/packages/"
pwsh ./test-client-assets.ps1 -WindEngine $tree
pwsh ./test-legacy-host.ps1 -WindEngine $tree -Window Race
pwsh "$tree/tests/WindowsLegacySmoke/Test-Desktop.ps1"
pwsh ./test-native-game.ps1 -WindEngine $tree -LastTrack 1
~~~

### 生命周期验证

- 在相同 Release Core 上分别使用旧的 24 项入口配置与自动发现。逐一对比 `InlineBorrows.Sites` 的方法签名及 IL 偏移，原来的 210 处全部匹配。新增 12 处分布在 ASTC GetPartitionIndex、ATC DecodeColor、ETC DecodeDiffFlip 和 PVRTC DecompressWord。分析沿 36 个被调用方法的参数继续追踪，包含 BclCompat.ReadAt 返回的只读元素引用。修正了对 init 赋值器 `void modreq(IsExternalInit)` 的求值栈计数。
- 从窗口实际使用的 WindEngine.dll 重新读取了全部 28 个方法。150 处在栈上，另 72 处共用 9 个 pinned byref 局部变量，5 个引用 BasisUastcBlock，4 个引用 Bc7Result。这些数字是静态使用点和局部变量数。Core 为 13,176 个方法，零阻塞、零省略，仍有 57 个返回托管引用并输出长度的入口。每个位宽实际验证 56 个访问器的 1,382 个元素地址以及一个泛型入口。
- `out/inline-borrows-1511838c-dd80-45f4-aaa6-32f2b67d863e` 中的独立样例在 .NET 10.0.16 与 CLR 2.0.50727.9188 双位宽均得到堆上写回 31、栈上副本 92/29。覆盖递归、切片、提前返回、GC、泛型元素引用和带 init 的结构体。拒绝返回借用引用、多层转交后转指针、字段保存、清空原变量后传出副本、分支或循环后调用委托、异常处理区和重绑固定参数。显式入口清单无法绕过检查。托管 net35 与 WP7 拒绝启用该原生选项。

### 应用对照

- 本地包 SHA256 `CA3DD20C322E423B9BEFD2C0D06CFA3C9EA8A8B1A8837D1F75E58E4773775BBC`，与还原缓存相同。MSBuild 原生、托管、再切原生通过，现代产物未覆盖。实际宿主使用的 WindEngine.dll SHA256 `770876CEB5F5BB377FD93862BDEE74B459E2F1615EABCEF2F59E4E7E1193D98B` 与独立工作树的包输出一致。
- `out/client-assets-2213381c-8717-4076-a2a2-a59e2a0e8e93` 从现代客户端构建开始验证了三份 bundle、两份 catalog、标题和比赛帧、存档、离线边界及扩充的纹理用例。双位宽与 .NET 10 的场景摘要为 `20B1F8B5FBC7966FF8FEDA8455FD605303E16926FB04782B1F81DEC5E50EA311`。13 组纹理解码各输入 512 份数据，比较输出与拒绝标志。新增 ATC 和 6 种 PVRTC 均各返回 512 份结果。完整纹理摘要 `A37C0C34795E16805A0FB1796C81EB52C3B57A33C85DB253FA4DAEE43C100AFE` 在此测试和窗口包输出上均匹配。
- 窗口复用了首轮 `out/client-assets-ce3d3775-f668-42bc-a8c9-eec9bf3ce3ca/game`，用 `-GameArtifacts` 和 `-Window Build` 生成 `out/host-61ede5cd-d022-42e3-91b1-1cd94150437c`，再以脚本的 `race` 和 `reload` 参数并行运行两个位宽。此配置的 Client、Game、Network 各有 847、2,280、107 个方法，报告均为零省略、零阻塞。通过 WinForms 消息输入，经过标题、模式、单人、比赛和结算。两次均第一名 1,354 分，第二关已解锁，新进程能从隔离存档读取 1,819 帧。原版 Direct3D9 后端在 Present 前回读的 `play-x86/complete.png`、`play-x64/complete.png` SHA256 均为 `26CC2C0D4AF2682B90C244B683A1A150DA58D8C0381B19BC9ADAFAB15719B64A`。本轮没有运行联网比赛。
- Windows.Legacy 的 PNG、UTF-16 输入、窗口缩放、音频、混合、回读和退出通过。另有 `out/reg12/results.log` 中 14 组回归通过。裁剪版第一关回放在 CLR 2 双位宽、.NET Core 3.1.27 加载的 Standard 2.0 和 2.1 与 .NET 10 一致，摘要 `9D52670FE9230D65539E2599705D716908CF6889DCFB27DDB8A921FA55EBC8A2`。
- 通过当前进程的 `CustomAfterMicrosoftCommonTargets` 临时选择 preview.12，使用 WP7.1 SDK 引用构建 WP7Smoke.xap，检查 9 个程序集并核对包内 5 个运行库。XAP SHA256 `2B3BF36A52E3A22089A4E981AFF6A90EBCE9F8F24E9E27AAFF6D53E525F26FC1`。构建保留 NVorbis 的 CA2265 警告。仅验证安全模式的 SDK 构建，本轮未运行 WPR、手机或模拟器。

## 2026-12-15 CLR 2 内联数组返回值

ILBackport 实验分支 `codex/intrinsic-lowering` 包含转换实现 `22e6525`、用例和桌面配置 `c4dc968`、本地包 `8310f56`。WindEngine 独立工作树 `codex/ilbackport-simd` 为 `9b7bcf4c`，仅改 Windows.Legacy 的配置、包引用及 README。Flipside 为未修改的 `13f9320`，现代游戏输入使用引擎 dev.90。以下命令在 ILBackport 仓库执行，`$tree` 指向独立工作树。

~~~powershell
pwsh ./test-package.ps1
pwsh ./test-span-returns.ps1
Copy-Item ./out/feed/ILBackport.Build.0.1.0-preview.11.nupkg "$tree/artifacts/packages/"
pwsh ./test-client-assets.ps1 -WindEngine $tree
pwsh ./test-legacy-host.ps1 -WindEngine $tree -Window Race
pwsh "$tree/tests/WindowsLegacySmoke/Test-Desktop.ps1"
pwsh ./test-native-game.ps1 -WindEngine $tree -LastTrack 1
~~~

### 方法及生命周期

- 本地包 SHA256 为 `4DF2D31C2192D4EB223D46231081EE10E874054553BA94C7A18DFC56DEE6C9FC`。按 preview.10 的 `OmittedMembers` 逐条比对 preview.11 的 `SpanReturns` 键，并用 Cecil 确认每个新签名在宿主实际使用的 WindEngine.dll 中存在。Core 方法数 13,119 → 13,176，省略 57 → 0，阻塞 0。对应 28 种内联数组各一对访问器和一个带动态长度的 BclCompat 泛型只读入口。
- 以上 57 个方法保留名称并更改签名。视图通过 ref 或 ref readonly 和 out 长度传递。现有明确指定的同步借用点仍可内联。此结果不代表完整保留 .NET 10 的二进制接口。
- `tests/native/CheckSpanReturns.cs` 用 CLR 2 动态方法直接调用公开与非公开类型中的访问器，未改被测 DLL。每个访问器取堆数组中第二个结构的首引用，触发 GC 后逐项与字段地址比较。x86 和 x64 每边各通过 56 个内联入口、1,382 次地址比较，另用非零数组偏移及长度 7 验证泛型入口。按需处理的流写入、渲染常量、矩阵扫描及纹理解码另由应用测试验证。
- `out/span-returns-47efe457-b3b7-451b-b64b-7727dccafc16` 包含三个单独编译的现代程序集。两个库分别转换，应用不启用接口变换也能调用转换后的库。两层切片、值复制、GC 后写回、负下标、越界和整数溢出形状在 .NET 10.0.16 及 CLR 2.0.50727.9188 双位宽通过。直接编译的 net35 调用方也通过，给只读引用赋值产生 CS8331。裸指针捕获、未启用变换的转交、局部地址逃逸及未知调用均按预期失败。

### 应用回归

- `out/client-assets-f8a24c42-3088-4e99-a955-fd07f985ef2c` 的资源与纹理摘要分别为 `20B1F8B5FBC7966FF8FEDA8455FD605303E16926FB04782B1F81DEC5E50EA311` 和 `B35268B7AFB729BB38E9FC93AC65FB58B113BD349EA1B3B08CEEF6618409CBB1`。两份目录、三份 bundle 及离线缓存通过。
- 实测用 `-GameArtifacts` 复用上述目录下的 game，`-Window Build` 后分别启动 play-x86.exe 和 play-x64.exe 执行 race、reload。宿主目录为 `out/host-ce6ddd52-d87c-429d-9168-bd76174a2bd0`。Core SHA256 为 `B7AB06F8E230B8E90B57A4A8D645E9FB787239A927A44FE6D3CFEA0D8A9D972C`，与 MSBuild 产物一致。两边通过窗口菜单进入首关，均解锁第二关并在新进程读回 1,819 帧。D3D9 分别呈现 3,284 和 4,797 次。两张结算图 SHA256 均为 `26CC2C0D4AF2682B90C244B683A1A150DA58D8C0381B19BC9ADAFAB15719B64A`，与 preview.10 的第一名 1,354 分结算图一致。桌面冒烟通过输入、PNG、音频、混合、回读及退出。本次未重测联机。
- `out/reg11` 下 13 组回归均通过，含托管与原生内联数组、ATC、地址、构建包公开入口、通用指令转换、JSON、音频和原版 ZstdSharp 互解。另在 `out/game-cecb0c644c70474098b710b9eddcae8d` 跑裁剪版回放，CLR 2 双位宽与 .NET Core 3.1.27 上的 Standard 2.0、2.1 均与 .NET 10 匹配。
- WP7Smoke 仅在本次测试进程覆盖包版本为 preview.11，沿用安全模式。XAP SHA256 为 `3B59A4531F74D05AF09F87AB40E542931E4D04AD050CBF607A5E89D09A405FFB`，9 个程序集通过 SDK 引用和安全检查。未运行 WPR、官方模拟器和真机。引擎编译仍有 NVorbis 的 CA2265 警告。

## 2026-12-15 System.Memory 的公开入口和 CLR 2 泛型引用

本地构建使用 ILBackport `codex/intrinsic-lowering` 的 `ca19259`，另有独立包测试 `5e5ef0e`。WindEngine 在 `codex/ilbackport-simd` 工作树提交 `1a197311`，只调整 Windows.Legacy 的本地包版本和说明。Flipside 为 `13f9320`，现代游戏输入使用引擎 dev.90。包 `ILBackport.Build.0.1.0-preview.10.nupkg` 的 SHA256 为 `DDB163D86B049689BCCD0FF116DD8925633C2F17056B5E2E87E3D7439C494DF0`。宿主和该包的 net35/Legacy.dll 均为 `BD973162CE589B4DCCF90A46C03D521AA7D113CB2BC45D0E0FB0A6F2B3771B2C`。以下命令在 ILBackport 项目中执行，`$tree` 指向隔离的 WindEngine 工作树。

~~~powershell
pwsh ./test-native.ps1
pwsh ./test-json.ps1
pwsh ./test-package.ps1
pwsh ./test-public-api.ps1
pwsh ./test-addresses.ps1
Copy-Item ./out/feed/ILBackport.Build.0.1.0-preview.10.nupkg "$tree/artifacts/packages/"
pwsh ./test-client-assets.ps1 -WindEngine $tree
pwsh ./test-legacy-host.ps1 -WindEngine $tree -Window Race
pwsh ./test-legacy-host.ps1 -WindEngine $tree -Window Online -Relay
pwsh ./test-native-game.ps1 -WindEngine $tree -LastTrack 1
pwsh "$tree/tests/WindowsLegacySmoke/Test-Desktop.ps1"
~~~

### 类库与检查

- System.Memory 4.6.3 net462 取消手列方法入口。配置显式指定 12 个由 Legacy 提供的顶层类型，包含 Span、Memory、MemoryManager 和 BinaryPrimitives。原库转换产物有 51 个类型、310 个方法。Cecil 对照公开和受保护的方法签名，含可见的嵌套类型。共 361 个，108 个落在转换产物，253 个落在共享运行库。此检查不保证泛型约束、布局、反射结果或所有方法的行为完全相同。System.Text.Json 和 System.IO.Pipelines 保留全部方法。
- `out/json-test-ebdc80cf-ac9f-425c-94e0-e1f9868bc71d` 中 .NET 10 与 CLR 2.0.50727.9188 x86、x64 输出一致。覆盖字符串切片和原对象身份、GC 期间固定、数组和管理器偏移、多段序列、ref 枚举、反向重叠和错位拒绝、大小端、Base64、JSON DOM、序列化和管道。调用方已固定的数组在 Memory.Pin 时会另外申请独立句柄。
- `test-public-api.ps1` 直接从本地包运行工具，验证受保护的嵌套成员、无方法的结构体和显式私有反射入口。新增受保护入口若依赖缺失，转换失败且无 DLL 输出。`test-native.ps1` 检查同名用户类、正负字节偏移、字段和数组别名经 GC 后的写回、对齐块操作、开放泛型转换默认拒绝和显式开启后的宽度及引用检查。WP7 仍拒绝 unsafe。MSBuild 原生、托管、再切回原生的缓存测试通过。
- 另测 guards、backfills、protocol、inline、views、inline-atc、media、zstdsharp。原版 net9.0 ZstdSharp 与降级库双向互解，Markdown、MP3 和 Ogg 音频测试通过。netstandard2.0 和 netstandard2.1 在 .NET Core 3.1.27 承载的裁剪回放与 net35 双架构和 .NET 10 一致，摘要 `9D52670FE9230D65539E2599705D716908CF6889DCFB27DDB8A921FA55EBC8A2`。这组回放使用受限解码器。

### 实际入口与边界

- `out/client-assets-d65015e7-146c-4559-a9fa-80b9de8c7b4c` 中两份目录及三份 bundle 的缓存检查通过。20 个菜单、481 个精灵、9 个音效和 2 首音乐。两种位宽资源摘要 `20B1F8B5FBC7966FF8FEDA8455FD605303E16926FB04782B1F81DEC5E50EA311`。桌面引擎转换报告列出 29 个 AsReadOnlySpan 和 28 个 AsSpan 省略项，涉及内联数组视图。游戏窗口的 Client、Game 和 Network 三个转换报告均无省略或拒绝。兼容库和平台壳仍直接面向 CLR 2 编译。
- 两次宿主测试用 `-GameArtifacts` 复用上述目录下的 game。单机实测先用 `-Window Build`，再分别启动 play-x86.exe 和 play-x64.exe，使用各自独立存档目录依次执行 race 和 reload。证据在 `out/host-183f915c-f9dc-4756-95a2-1aa7cd45a6b1`。菜单到首关结算均为第一名 1,354 分，解锁第二关。D3D9 分别呈现 3,328 和 4,880 次，回读的 complete.png 均为 `26CC2C0D4AF2682B90C244B683A1A150DA58D8C0381B19BC9ADAFAB15719B64A`，独立进程读回 1,819 帧。WindowsLegacySmoke 两种位宽均通过 UTF-16 输入、PNG、窗口缩放、音频、纹理混合、回读和退出检查。
- `out/host-a8803b63-c5ae-4f72-b4cb-0c72b6532490` 使用回环地址上的现代服务端。x86 与现代端、现代端与 x64 两组均为 260 帧、11 个相同校验值。x64 与 x86 双端逻辑回放 2,660 帧，107 个校验值相同，最终为 `239D3D68`。另开两个 CLR 2 窗口通过大厅建房、加入和进入比赛，18 个共同采样点相同。没有验证公网服务或两窗口联机结算。
- WP7Smoke 的项目默认引用仍为 preview.2。仅测试进程设置 `CustomAfterMicrosoftCommonTargets`，在 wp71 目标更新 ILBackport.Build 的版本为 [0.1.0-preview.10]。运行工作树的 `tests/WP7Smoke/Build-Xap.ps1 -PhoneRefs <ILBackport/out/sdk/refs>`，检查实际包目录和运行库哈希。XAP 的 SHA256 为 `E10B5F6A3705698CCBDEF1C657C348F89F083933139CF7C4907D1CC0E85EBA77`。9 个程序集通过 SDK 2.0.5.0 引用和安全检查。该示例使用 WP7 专用受限配置。未分别重测 Flipside 手机包、WPR、官方模拟器或真机。

## 2026-12-15 同一份 net9.0 ZstdSharp 的桌面转换

实验分支为 ILBackport `codex/intrinsic-lowering` 的 `df8c03c` 和 WindEngine 工作树 `codex/ilbackport-simd` 的 `4da0a716`，游戏为未修改的 Flipside `13f9320`。本地 ILBackport.Build 0.1.0-preview.9 的 SHA256 为 `2C0FE4B2DFAAC029AA74C74C1B7453D23F4DCEE7C662540CFE44EE080D903724`。以下命令中的 `$tree` 指向包含 Windows.Legacy 的实验工作树。

~~~powershell
pwsh ./test-guards.ps1
pwsh ./test-zstdsharp.ps1
pwsh ./test-zstdsharp.ps1 -InputFramework net462
pwsh ./test-package.ps1
Copy-Item ./out/feed/ILBackport.Build.0.1.0-preview.9.nupkg "$tree/artifacts/packages/"
pwsh ./test-client-assets.ps1 -WindEngine $tree
pwsh ./test-legacy-host.ps1 -WindEngine $tree -Window Race
pwsh "$tree/tests/WindowsLegacySmoke/Test-Desktop.ps1"
~~~

- 现代构建、脚本和 MSBuild 插件的 ZstdSharp.Port 0.8.8 输入均为 net9.0，SHA256 为 `B285BB9F59928BECB8E048BF2A75E872F6555F8773D7B72386A9F77F447F425C`。转换保留 287 个类型和 1,313 个方法。折叠 189 处硬件判断，删除 1,245 条不可达指令、12 个无用局部变量及一个私有 `ZSTD_row_getSSEMask`。没有提供通用 SIMD 模拟。存活调用、循环回边、取地址的局部变量和分支合流的反例均阻止输出。
- 保留原库的标量压缩及解压。两种输入在 CLR 2 x86、x64 与 .NET 10 双向互解空帧、字典帧、单线程及双工作线程数据，另测 GC 后读取、截断拒绝、偏移和流式读写。去掉单方法 JIT 优化例外时 net9.0 输入仍在 x64 字典压缩中触发访问冲突。非密封 Stream 的数组重载转发曾造成栈溢出，已验证继承后的虚分派和显式基类调用。
- `out/client-assets-3421eca1-2ac8-4ee9-bdb8-e2c7411ec97d` 中两份目录和三份 bundle 的离线缓存逐项通过，资源和纹理摘要与下节相同。窗口实测复用此次现代游戏输出，运行 `-Window Build -GameArtifacts <该目录下的 game>` 后分别启动两个 exe 的 `race` 和 `reload` 模式。宿主加载的 ZstdSharp.dll 与工作树 MSBuild 转换产物 SHA256 同为 `D6C17DB48B020B9D350AE8C2958FECF45A5B383DB0D823C1123E125474D998AB`。
- `out/host-abb9cadf-1f7a-47f0-80ce-165053e4d496` 中，CLR 2.0.50727.9188 x86、x64 均从菜单正常跑完首关并解锁第二关，新进程读回 1,819 帧。D3D9 分别呈现 3,330 和 4,855 次。两张结算图均与下节第一名 1,354 分的截图逐字节相同。两种位数宿主的 PNG、输入、音频、JSON、回读和退出测试通过。本轮未重测联机，WP7 仅回归 SDK 引用及安全模式。
- 另在独立工作树运行 test-native-game.ps1 -LastTrack 1。裁剪版 net35 x86、x64 和 .NET Core 3.1.27 加载的 netstandard2.0、netstandard2.1 回放摘要均与下节相同。此回放仍使用受限解码器，原版 ZstdSharp 的覆盖由上面的互解、资源和窗口测试提供。

## 2026-12-15 原版 ZstdSharp、JSON 和跨库内联数组视图

Windows 本地构建使用 ILBackport `0a5a260`、WindEngine `a457cac3` 和未修改的 Flipside `13f9320`。本地 ILBackport.Build 0.1.0-preview.8 的 SHA256 为 `C0567053FFF2B19EE63FF813B04866B174D549158BE8E3C0480EEB3855E05493`。先运行 `pwsh ./test-package.ps1`，再将 nupkg 复制到相邻引擎的 `artifacts/packages`。使用 .NET 10.0.16 和桌面 CLR 2.0.50727.9188。宿主的现代游戏输入仍使用 WindEngine 0.1.0-dev.90，桌面引擎和图形后端来自相邻源码。

### 原库和调用方

- `pwsh ./test-zstdsharp.ps1` 使用 ZstdSharp.Port 0.8.8。现代选择 net9.0，降级输入选择同版本 net462。原库标量实现的 290 个类型、1,282 个方法全部保留。桌面 Core 的 `AssetZstdDecoder` 直接引用无强名称的 `ZstdSharp.Decompressor`。桌面宿主目录不含 `ILBackport.Zstd.dll`。net9.0 的 SIMD 和类型关联原生内存分配仍不支持直接转换。
- 首次实跑在 x64 的字典压缩中触发 `FSE_encodeSymbol` 访问冲突。二分 JIT 优化开关，发现单独给调用方 `ZSTD_encodeSequences_body` 设置 `NoOptimization` 即可消除复现。实测输出只标记这一个方法。三种运行环境双向互解空帧、8,192 字节原始字典帧及 5,000,123 字节单线程和双工作线程帧。另测非零偏移、流式刷新、截断拒绝和失效方法签名。未覆盖所有压缩选项。
- `pwsh ./test-json.ps1` 转换 net462 的 System.Text.Json 10.0.16 和 System.IO.Pipelines 10.0.16，分别保留 4,619 和 522 个方法。统一内部空标记 `IsExternalInit`，解决源生成调用 `JsonObjectInfoValues<T>.set_ObjectCreator` 时的签名不匹配。CLR 2 的动态方法调用自身的 `CreateDelegate`。DOM、反射对象与列表、init 属性、异步流、管道、关联取消在 x86 和 x64 与现代输出一致。System.Memory 4.6.3 仍按 56 个入口选取 275 个方法。未验证任意转换器和全部异步行为。
- `pwsh ./test-client-assets.ps1` 对比两份 catalog 和三份原版 bundle 的下载与离线缓存。20 个菜单、481 个精灵、9 个音效、2 首音乐，标题动画含 93 个原始帧和 541 个世界帧。x86、x64 和现代结果 SHA256 均为 `20B1F8B5FBC7966FF8FEDA8455FD605303E16926FB04782B1F81DEC5E50EA311`，纹理解码均为 `B35268B7AFB729BB38E9FC93AC65FB58B113BD349EA1B3B08CEEF6618409CBB1`。此脚本的网络程序集只测试离线子集。
- 同一脚本编译引用现代 Core 的外部调用方，用 `TriangleVertices.AsSpan()` 和 `AsReadOnlySpan()` 跨 GC 读写并检查复制和上下界。也用包内工具与宿主目录中的 Core 单独验证。视图继续返回的反例在转换时失败。生产者显式公开展开后的字段，六个返回 Span 的方法仍不出现在 net35 程序集中，两个内部类型仍只支持已识别的引擎用法。

### 实际桌面窗口

`pwsh ./test-legacy-host.ps1 -Window Online` 构建的同一组 exe 另用独立存档目录分别运行 `race` 和 `reload`，等价单人入口为 `pwsh ./test-legacy-host.ps1 -Window Race`。本机记录位于 `out/host-7f156588-4beb-4748-85a6-64b6e2e03347`。19 个 DLL 中 15 个来自转换，平台、桌面系统库装载器、Legacy 和 WebSocket 适配层直接为 net35 编译。原版 Client、Game 和 Network 分别保留 847、2,280、107 个方法。窗口以消息输入完成标题、模式、单人选关和比赛，经原版降级 D3D9 后端读回结算画面。

| CLR 2 | Present 次数 | waveOut 非静音块 | 首关排名及得分 | 新进程读回 |
| --- | ---: | ---: | --- | --- |
| x86 | 3,110 | 8,764 | 第 1 名，1,354 分 | 1,819 帧，解锁第二关 |
| x64 | 4,510 | 7,504 | 第 1 名，1,354 分 | 1,819 帧，解锁第二关 |

两份 `complete.png` 的 SHA256 均为 `26CC2C0D4AF2682B90C244B683A1A150DA58D8C0381B19BC9ADAFAB15719B64A`。窗口并发运行，呈现次数不用于性能比较。双窗口经本机 .NET 10 中继建房、加入及开赛，25 个重合状态校验值一致。未跑完整联机比赛。引擎仓库 `pwsh ./tests/WindowsLegacySmoke/Test-Desktop.ps1` 在两种位数均通过 PNG、UTF-16 输入、视口、纹理混合和回读、JSON 设置与释放检查。

`pwsh ./test-native-game.ps1 -LastTrack 1` 在 net35 x86、x64 及由 .NET Core 3.1.27 加载的 netstandard2.0、netstandard2.1 上与现代首关回放一致，SHA256 为 `9D52670FE9230D65539E2599705D716908CF6889DCFB27DDB8A921FA55EBC8A2`。这个独立回放配置仍使用裁剪版 Core、Game 和受限解码器。完整桌面客户端的验证以实际窗口为准。

另运行 `test-addresses`、`test-backfills`、`test-protocol`、`test-native`、`test-inline`、`test-views`、`test-inline-atc` 和 `test-media`。手机相关仅做 SDK 编译或引用检查，未在 WPR、官方模拟器或手机实跑。WP7 仍然使用安全模式，桌面的 unsafe 原库转换不适用于该目标。

## 2026-12-15 Windows.Legacy 应用、音频与双窗口联机

ILBackport `9ba0dc6`、WindEngine `5cb4a8ea`、Flipside `13f9320`。使用本地 ILBackport.Build 0.1.0-preview.6，SHA256 为 `328D153EF3C3B4893BE9DF92C51ABA607158D963AFA951A0AC1A564ACB1C5378`。这些是本地源码构建，未发布平台包。测试使用同级目录下的原版游戏、关卡资源和中继，Flipside 无修改。

### 复现

在 Windows 上从 ILBackport 仓库运行以下命令。构建包需要 WP7 SDK 引用，默认目录为 `out/sdk/refs`。游戏的现代构建使用已还原的 WindEngine 0.1.0-dev.90。实际桌面 Core、D3D9 和平台均从相邻引擎源码构建。需要 .NET 10 SDK、.NET Framework 3.5 和可用的图形及音频设备。

```powershell
pwsh ./test-package.ps1
New-Item -ItemType Directory -Force ../WindEngine/artifacts/packages | Out-Null
Copy-Item ./out/feed/ILBackport.Build.0.1.0-preview.6.nupkg ../WindEngine/artifacts/packages/
pwsh ../WindEngine/tests/WindowsLegacySmoke/Test-Desktop.ps1
pwsh ./test-legacy-host.ps1 -Window Race
pwsh ./test-legacy-host.ps1 -Window Online -Relay
```

`-Window Build` 仅生成程序。脚本先核对平台构建清单里的工具和库哈希，再用同一版本的 build35 转换 Flipside.Game、Flipside.Network、Flipside.Client。游戏使用 [network.net35.json](flipside/network.net35.json)，保留网络程序集的 14 个类型、107 个方法，未替换 Connect。独立资源测试 `test-client-assets.ps1` 仍额外检查主动禁用联机的配置。其可选窗口测试转调新宿主。

在输出目录中，直接启动 `net35/play-x86.exe` 或 `net35/play-x64.exe` 可手动游戏。可将独立的数据目录作为第一个参数。默认读写程序目录下的 `local-test-data`。联机测试另构建原版 .NET 10 服务端，绑定本机环回地址的动态端口，退出时清理子进程。

### 桌面运行证据

- Windows.Legacy 的 `Run(factory, storage)` 创建真实引擎应用。客户端测试不再自建窗体、调用 Tick、模拟时间或自行执行 Present。使用窗口消息输入，在平台的 BeforePresent 事件中直接回读 D3D9 后缓冲。测试进程通过反射观察游戏界面、赛程、存档和音频计数。未修改比赛状态。最终程序还分别以无参数模式运行 15 秒，向自己的窗口发送 WM_CLOSE 后均返回 0。
- 单人赛使用与双窗口联机测试相同的一组 net35 文件。CLR 2.0.50727.9188 x86 和 x64 均通过片头、主菜单、单人选关、三圈第一名、1354 分、解锁第二关，重启读出 1819 帧。动态比赛截图随插值时点不同，结算 PNG 和 63 字节存档分别与此前实验宿主的结果逐字节相同。未做现代客户端窗口像素对照。
- 音频用引擎原版解码、混音和限幅器，通过 WinMM 默认设备输出 44100 Hz 立体声 PCM16。计数只统计 WHDR_DONE 返回的缓冲，非静音块至少有一个采样非零。自动化只降低测试程序的混音音量。三块缓冲时，x64 隐藏窗口 96.04 秒完成 2938368 帧，常规窗口 95.93 秒完成 2947584 帧。脱离图形与游戏，依次使用 3、4、5、6、3 块 512 帧缓冲独立测量，完成速率分别为 30712、44262、44130、44136、30881 帧/秒。选择四块后，WindowsLegacySmoke 在 x86、x64 分别测得 43944 和 44212 帧/秒。
- 两个单人窗口同时运行四块缓冲的最终版本。x86 用时 104.65 秒，3226 次 Present，完成 4597248 个音频帧，8264 个非静音块。x64 用时 95.58 秒，4841 次 Present，完成 4199936 个音频帧，7491 个非静音块。计时包括窗口和应用初始化。这些是设备返还的计数，未验证音箱听感、全程无断音或切换输出设备。
- 两个游戏窗口从主菜单进入联机大厅，使用 Ctrl+A、字符输入和鼠标设置中继地址与房间号。x64 建房，x86 加入。均完成异步赛道加载并在第一关比赛。比较第 145 至 175 帧区间中双方都观察到的 25 帧，校验值逐一相同，第 175 帧为 `E61D6B08`。房主使用游戏生成的随机种子，跨次运行可不同。此项验证到比赛中途。
- 在调整音频缓冲之前，另用原版 Flipside.Peer.Checks 和 Flipside.Server 验证协议。x86 对 .NET 10 和 .NET 10 对 x64 均完成 260 帧，各 11 次校验一致，最终为 `9EDA13EF`。x64 对 x86 通过原始 `track1-dual.inputs` 运行完整 2660 帧，107 次校验一致，最终为 `239D3D68`。这项覆盖双人比赛终点，不经过窗口。
- [SocketChecks](tests/native/SocketChecks.cs) 在两种位数验证多个通道等待者、关闭、故障、取消、重置期限、非零偏移的分片接收、Ping/Pong、关闭帧、错误握手、非法掩码和断线。可选组件仅支持 [RFC 6455](https://www.rfc-editor.org/rfc/rfc6455.html) 的明文二进制客户端子集，详见[转换说明](docs/conversion.md)。未验证跨机器网络或公网条件。
- 实际进入大厅曾在 UiLayoutContext.Track 触发 EntryPointNotFoundException。原因是 CLR 2 无法把属性返回的 `IEqualityComparer<object>` 当作 `IEqualityComparer<UiNode>` 调用。降级器现对受支持的构造函数插入带类型的比较器。另在切换编辑框时修复了没有预编辑却发出组合取消事件引起的焦点重入。WindowsLegacySmoke 测试键鼠、UTF-16 代理对、控制字符、中文设置、视口变化、D3D9 纹理混合和清理。没有测试原生输入法候选框。

本地包通过内容检查、MSBuild native → safe → native 切换及 README 示例。另通过 test-native-game、test-addresses、test-backfills、test-protocol、test-native、test-inline、test-views、test-inline-atc、test-json、test-media、test-client-assets。第一关独立逻辑回放在 CLR 2 x86/x64、.NET Core 3.1.27 承载的 netstandard2.0/2.1 与 .NET 10 上均为 `9D52670FE9230D65539E2599705D716908CF6889DCFB27DDB8A921FA55EBC8A2`。本轮 WP7 只做编译和 SDK 检查，没有在 WPR、官方模拟器或手机上运行。

| 本次 net35 产物 | SHA256 |
| --- | --- |
| WindEngine.Platforms.Windows.Legacy.dll | `22739D434D150F094EA309E4775142ADA22B9F46CE5E1423BC82A55BD5402CAA` |
| WindEngine.dll | `0491C8CF6CFD704E9873E0578903643F253EEF53FCBF301A0FF90B72ACBEFB68` |
| WindEngine.Graphics.Direct3D9.dll | `5561A01B3A8E5DECBAEEDB868B517D344B292F1C7AE05C2B0CB3F9830CBAD6A4` |
| Flipside.Game.dll | `9C7204350B7913569E82D13E9990AA81A6E4651C1035F11F6B20B6EC059A2ECC` |
| Flipside.Client.dll | `05CE67D5C36CC76137E55D62A50C54DD4A3819653855BEADCBCB4538693F9F74` |
| Flipside.Network.dll | `F984F48AAD60F3361CBF33E63908FACCFBDCA460B694E24F3BA40F232E030F3E` |
| ILBackport.WebSockets.dll | `F03F62E6E6E2B441C58704DC49399518F461DC992803CEAF632D719573DDC1D4` |

## 2026-12-15 原版 System.Text.Json 与 Flipside.Client 桌面单人赛

ILBackport 从 `d7b70c7` 到 `befac52`，WindEngine `a4000465`，Flipside `13f9320`。这轮只改 ILBackport。桌面使用 net35 unsafe，基线为 .NET 10.0.16。以下命令在 Windows 的 ILBackport 仓库根目录运行，游戏和引擎使用相邻检出。

### 复现和结果

1. `pwsh ./test-json.ps1` 从 NuGet 包的 net462 资产转换 System.Text.Json 10.0.16、System.Text.Encodings.Web、Microsoft.Bcl.AsyncInterfaces、System.IO.Pipelines 和 System.Memory 4.6.3。JSON 按[方法入口](profiles/json-net35/serializer.json)裁剪，保留 381 个类型和 3341 个方法。原库负责 UTF-8 解析、DOM 和源生成元数据反序列化。CLR 2 x86 和 x64 对菜单、资源索引、片头共 26137 个节点的结果均与现代基线一致。另测 Clone、转义、指数和非法输入。未覆盖任意反射序列化和自定义转换器。
2. `pwsh ./test-client-assets.ps1 -Window Race` 在独立目录重建程序集。AssetDelivery 从本机 HTTP 服务获取两个 catalog 和三个 bundle，校验 404、取消、五个文件的原始字节和离线缓存重开。通过 ResourceManager 和原客户端读取 20 个菜单、481 个精灵、9 个音效和 2 首音乐的索引。原版 TitleFrameJson 读出 93 条原始绘制命令和 541 条世界绘制命令。三组结构化快照 SHA256 均为 `20B1F8B5FBC7966FF8FEDA8455FD605303E16926FB04782B1F81DEC5E50EA311`。同时检查存档覆写、固定槽损坏恢复、归档发布及恢复。
3. 同一脚本比较 ASTC、BC6H、BC7、ETC2、UASTC 解码及 UASTC 转 BC7，每组 512 块。计入无效块标记后，.NET 10、CLR 2 x86 和 x64 的 SHA256 均为 `B35268B7AFB729BB38E9FC93AC65FB58B113BD349EA1B3B08CEEF6618409CBB1`。x86 最初有 146 字节差异，现对两个已审查方法启用 `RoundSingles`。
4. `-Window Race` 另起两个真正的 WinForms 进程，使用原 WindowInput、FlipsideApp.Initialize/Tick 和降级后的 WindEngine.Graphics.Direct3D9。自动化在窗体上触发鼠标和按键事件，从片头进入标题、模式、单人选关及第一关，按比赛帧跳跃和转向。反射读取界面和比赛进度以安排输入，未修改比赛状态。固定步长 40 ms，未测性能。直接在 Present 前回读 D3D9 后缓冲。CLR 2.0.50727.9188 x86 和 x64 分别 Present 2330 和 2327 次，均三圈第一名、1354 分、解锁第二关，游戏写出 63 字节存档。分别重启新进程读回第一关 1819 帧纪录。
5. 不带参数启动本次输出目录中的 `net35/play-x64.exe` 或 `net35/play-x86.exe` 可手动操作。手动模式用实时时钟和程序目录下的 `local-test-data`。另外以隐藏窗口无参数启动两个程序，均初始化客户端、保持运行，向各自的窗体发送 WM_CLOSE 后退出码均为 0。整局验证使用自动输入和各自的 `play-x86`、`play-x64` 目录。窗口宿主只用于实验，未接音频设备、全屏或联机。

本次重建的两种位数比赛截图、结算截图和存档逐字节一致。标题画面的背景赛车位置随抓帧时点变化。没有做 .NET 10 窗口逐像素比较。

| 文件 | SHA256 |
| --- | --- |
| race.png | `901A5457E839C74BFF5625248FC67D7E9F0B2F84F6FA64CFDD4016EE8D2F8DFB` |
| complete.png | `26CC2C0D4AF2682B90C244B683A1A150DA58D8C0381B19BC9ADAFAB15719B64A` |
| userdata/flipside.bin | `A47185E725785FD0E05909935C92ABBEBC365E0825DFCAC67405DE8F24BE8C9F` |
| net35/WindEngine.dll | `C59563991F82A933F0AF2D646BB65A617DDB2D18B41B4A18DB052473AEA74612` |
| net35/WindEngine.Graphics.Direct3D9.dll | `2F08B821E591772FAFF5380D31791EB88DEAEFC3082DEB416AB320376D7FED78` |
| net35/Flipside.Game.dll | `66CB9EE9094FDB43DE4ADF7438F7B0ADCF292123AFFDDE64D178D5F560A7AD63` |
| net35/Flipside.Client.dll | `8CF4EB7CC4B1748A0B3E923F4C1B7184FB795BA767805AB0B4629C6AC3E12FBD` |

### 覆盖范围与回归

- Flipside.Client 保留 64 个类型、847 个方法，两个边枚举边删除的资源清理循环使用字典快照。Flipside.Game 包含 FlipsideResources，共 145 个类型、2280 个方法。客户端和游戏均未按入口裁剪。Flipside.Network 使用[离线配置](flipside/offline.net35.json)，只保留客户端依赖的 10 个类型、55 个方法。Connect 明确抛出 PlatformNotSupportedException。尚缺 WebSocket 传输、完整异步通道和池化异步构建器。
- WindEngine 保留 1437 个类型、13119 个方法。TriangleVertices、ColorTargetIds、ShaderTextureIds 上共六个公开的 AsSpan 和 AsReadOnlySpan 方法仍被排除，无法保证返回地址在 GC 后有效。部分内部转发方法折叠到调用点。跨库内联数组字段可见性、固定引用和同步借用限制见[转换说明](docs/conversion.md)。D3D9 保留 109 个类型、506 个方法，测试移除了旧配置的拒绝方法和解码重定向。使用系统 d3d9.dll，无 SharpDX 和整帧软件光栅上传。
- `pwsh ./test-media.ps1` 检查原版 Markdig 的引擎 Markdown 输出和 NLayer、Vorbis 解码、定位与混音。40960 个音频样本与 .NET 10 的最大绝对差为 x86 约 9.69 × 10⁻⁸、x64 约 2.24 × 10⁻⁸。
- `pwsh ./test-native-game.ps1 -LastTrack 1` 仍用独立的精简回放配置。CLR 2 x86、x64 及 .NET Core 3.1.27 承载的 netstandard2.0、2.1 与 .NET 10 的逻辑回放 SHA256 均为 `9D52670FE9230D65539E2599705D716908CF6889DCFB27DDB8A921FA55EBC8A2`。
- 另通过 test-package、test-native、test-protocol、test-inline-atc、test-addresses、test-backfills、test-inline、test-views。用隔离的 `out/dom-feed` 验证 MSBuild 在 native、safe、native 之间切换且现代输出不变。未发布新包。WP7 只检查部分用例编译和 SDK 引用，未验证这套桌面 JSON 与客户端配置在 WP7 的运行情况。

## 2026-12-15 局部 InlineArray、跨类型字节访问与 ATC 解码

ILBackport 本地提交 `d5b6cfe`、`205796e`、`b4dd035` 和 `c65064c`。WindEngine `a4000465`，Flipside `13f9320`。本次只修改降级器。用独立的 `out/alias-feed` 测试本地构建包，未覆盖工程正在使用的 preview.3 包。

- `pwsh ./test-views.ps1` 使用 `/unsafe-`。在 .NET 10.0.16 上，`int[4]` 经 `object` 再 `as byte[]` 得到 null，`Unsafe.As<byte[]>` 保留原对象及长度 4。只检查后者的类型与长度。用 `MemoryMarshal.AsBytes` 得到 16 字节，`MemoryMarshal.Cast<int,byte>` 同样能改写原数组。CLR 2.0.50727.9188 和 .NET 10 上 `Buffer.SetByte(words, 1, 1)` 均把首个零值改为 256，`BlockCopy` 的副本不共享写入。
- `pwsh ./test-inline.ps1` 对 net35 safe 和 unsafe 分别在 CLR 2 x86、x64 检查局部值复制、多个租用同时存活、提前返回、循环 1000 次、异常、GC、清零和桶复用。检查生成的构造函数和清理 IL。三种配置都拒绝从对象字段返回视图和把视图交给未验证调用的负例。限制见[局部视图](docs/conversion.md#inlinearray-的局部视图)。
- `pwsh ./test-inline-atc.ps1` 构建相邻仓库的 net10.0 Core，也可通过 `-Core` 指定已有 DLL。输入 SHA256 为 `27A70B1193D9E3D75C87924D7E313097BB37DDA54A9E9FEB4ADAACBF78C5757A`。以原程序集为基线，仅选取同一 DLL 中的 `AtcDecoder` 及其依赖进行转换。测试宿主用动态方法调用内部入口 `DecodeColor`。两种调色板模式各 128 块，共 4096 个 RGBA 像素。CLR 2 x86/x64、safe/unsafe 四组输出与现代基线均为 `0CEF7FDA9B34E4CFB14534819417D0E40F3CCE90C204AA18BA22630445360974`。另检查生成的栈视图或受保护的借用和写回。测试没有覆盖纹理上传及游戏窗口。
- `pwsh ./test-backfills.ps1` 在 .NET 10 和 CLR 2 x86/x64 检查选定 API，包含 SHA-256 目标过短后重试和复位、负时间戳、切片标识、枚举、取消、Faulted 状态和桌面同类型 `AsRef`。另通过 `test-protocol.ps1`、`test-native.ps1`、`test-package.ps1 -Feed ./out/alias-feed`、`test-addresses.ps1 -Feed ./out/alias-feed`。WP7 仅编译及 SDK 引用检查，未运行手机或模拟器。
- `pwsh ./test-native-game.ps1 -LastTrack 1` 核对五个已安装资源，并回放 Flipside.Game 第一关。CLR 2 x86/x64 和 .NET Core 3.1.27 承载的 netstandard2.0 与 2.1 都与 .NET 10 基线相同，输出 SHA256 为 `9D52670FE9230D65539E2599705D716908CF6889DCFB27DDB8A921FA55EBC8A2`。未转换完整 Flipside.Client。

全量检查采用 Windows Legacy 的 Core 配置去掉 `Include`、`OmitMembers`、`DropResources`，保留原有类型映射和依赖，net35 开启 unsafe，并禁用兼容子集输出。749 组中，直接受阻从 50 降到 33，间接受阻从 414 变为 421，能保留的组从 285 增至 295。全量转换按预期失败。公开或未证明生命周期的视图返回、部分 SIMD、异步流、JSON、音频及 Markdown 依赖等仍受阻。该计数只描述本次 IL 和配置，不等同于运行覆盖率。

## 2026-12-15 桌面原生 Span 与 .NET Standard 资源回放

本地构建 `ILBackport.Build 0.1.0-preview.3`，未上传。公开版本仍为 `preview.2`。

- `pwsh ./test-native.ps1` 检查 CLR 2.0.50727.9188 x86 和 x64 的原生视图、切片、重叠复制、托管引用、固定、GC、原生分配与非对齐读写。测试同时检查保留的 IL 和 safe/WP7 拒绝路径。Standard 2.0 和 2.1 的探针在 .NET Core 3.1.27 上运行，覆盖 ref struct、注销、取消与 Task.WaitAsync。
- `pwsh ./test-native-game.ps1 -LastTrack 2` 使用 WindEngine `b440493d`、Flipside `13f9320` 和游戏的 dev.90 构建依赖。5 个已安装资源文件哈希相同，各目标均将资源目录和 bundle 交给降级后的 WindEngine 加载。没有部署 XML 关卡或 Levels.dll。net35 的常驻内存测试另行确认持有固定句柄时处置所有者的行为。
- .NET 10.0.16、CLR 2 x86/x64、.NET Core 3.1.27 承载的 netstandard2.0/2.1 的完整回放文本 SHA256 均为 `3B14D7B845237FE8461A4625572B80E061FF8FC8C613178D68477135B261C638`。第一赛道 2660 帧、1331 分、校验值 `239D3D68`，第二赛道 25569 帧、0 分、校验值 `0DA22188`。回放核对状态和绘制命令摘要，未操作游戏窗口。
- `test-package.ps1` 验证本地包、源码示例和两次模式切换。`test-addresses.ps1` 与 `test-protocol.ps1` 覆盖托管降级。WP7 仅执行 SDK 检查。自动 MSBuild 转换仍限 net35。
- `test-d3d9.ps1` 与 `test-build.ps1 -SkipPack` 使用既有固定快照（引擎 `e10c3766`）。独立的 Direct3D9 HAL 测试在 CLR 2 x86/x64 实际上传纹理、混合、呈现并回读，均与现代输出相同，SHA256 为 `BD350E8324DBF4291A6C0A08E7A1163888C0B5640281B861656AEBA2F9246ACA`。另验证增量缓存命中、陈旧依赖、缺失文件和不支持的 IL。

## 2026-12-14 [ILBackport.Build 0.1.0-preview.1](https://www.nuget.org/packages/ILBackport.Build/0.1.0-preview.1)

发布源码为 `74dea4bc404de1f6c55cb86e323fbbb6326d629f`，上传前 nupkg 的 SHA256 为 `5B5B98AA3EBFCDCD84C8F7A24784CA75818F2BBF4D61A1510FFA03F4F094A646`。主项目为 MIT，包内附带 Mono.Cecil 0.11.6 的原始许可。早期本地包 `0.1.0` 的应用专用配置、辅助程序集和图像解码依赖已从公开包移出。

- `.\test-package.ps1` 从包内 README 提取代码与项目配置，构建独立的 Scores 类库。仅导出 `src`、`runtime`、`build`、许可证和两个打包测试脚本到临时目录，也能打包并通过同一测试。
- 通过浏览器提交后，使用空包缓存、`--no-http-cache` 和 `--source https://api.nuget.org/v3/index.json` 成功还原。`dotnet nuget verify --all` 验证了仓库签名。除新增的 `.signature.p7s` 外，公开包的 14 项文件逐一与本地包字节一致。使用公共源还原的版本重新构建后，CLR 2.0.50727.9188 实测 `Score.Limit(-1)`、`Score.Limit(75)` 和 `Score.Limit(123)` 分别返回 0、75 和 100。
- `.\test-build.ps1 -SkipPack` 对同一份上传前的包使用外部配置和 `ILBackportSupport`。验证缺失和错误的辅助 DLL、缓存失效、缺失输出、错误 IL、设计时跳过和现代产物哈希。下列版本的 Core 与 Direct3D9 在 CLR 2 的 x86 和 x64 上均为 HAL，读回像素与 .NET 10 相同。游戏逻辑通过第一关 180 帧回放。`.\test-protocol.ps1` 通过。应用相关的操作说明见[集成测试](docs/integration.md)。

## 2026-12-14 原包 Direct3D9 及 ILBackport.Build 0.1.0

使用 `git archive` 导出 WindEngine `e10c37661b71feff7247a66dbb97fcf90dc7f88b` 的 Core 与 Direct3D9，Flipside 使用 `ece340515f2eb1c4609591e629e59a656b3f8e77`。未改动两仓库的分支、工作区或 Builder。ILBackport 的互操作与独立探针见 `84eb6fa`、`280a2d9`，打包及工程验收见 `f3efec3`、`dc2f12f`。实际游戏完整窗口验证另见下一节。

```powershell
.\test-d3d9.ps1
.\test-build.ps1
.\test-protocol.ps1
```

### 原生调用与降级边界

- `NativeProbe.dll` 在 net10.0 编译。默认配置首次报告 `Native Direct3DCreate9`、`calli in Run`、`localloc in Run` 和函数指针类型不支持。负例仍按预期失败。`DesktopInterop` 仅在 net35 显式开启，探针单独许可 `d3d9.dll!Direct3DCreate9`。验证 stdcall 参数与返回值，保留调用点签名，不把 COM 指针转为托管数组。默认路径仍拒绝此类签名，WP7 未启用。
- CLR 2.0.50727.9188 的 32 位、64 位宿主分别调用 `Direct3DCreate9(32)`，经 vtable 第 8 槽带适配器编号和输出指针连续调用 `GetAdapterDisplayMode` 256 次，均读到 2880×1800、格式 22。两边第 2 槽 `Release` 返回 0。未引入新原生 DLL，驱动沿用系统 d3d9.dll 和内核提供的符号加载。
- 旧引擎配置套到该上游版本首先出现 `Not a concrete operation WindEngine.Fonts.FontFace::LoadSvg`。针对该版本选取独立的严格 2D 配置，识别内联数组的简单转发包装，处理 `TriangleVertices.AsSpan` 直接供 `CopyTo` 消费的情况。驱动还遇到 `NativeLibrary.TryLoad`、`ReadOnlySpan<T>.GetPinnableReference`、`Unsafe.SizeOf<T>`、`Buffer.MemoryCopy` 和锁定表面字节视图。仅在选定读回方法内复制锁定字节，`ReadTexture` 正常返回时将临时 RGBA 数据写回原 int 数组。
- 首次运行两种位数均在 `D3D9GraphicsDriver` 报 `TypeLoadException`，缺少 `get_ComputeDevice`。转换器现在从已降级的引用程序集读取默认接口辅助方法，为直接实现非泛型接口的下游类型补齐转发。该驱动共补了 3 个槽。现代宿主最初未创建 `RenderContext` 而触发空引用，随后两套宿主均显式创建上下文。未改动上游驱动代码。

### 硬件 2D 端到端

- 同一份 `tests/d3d9/RenderHost.cs` 分别面向 .NET 10.0.16 x64 及 Framework 3.5 x86、x64 编译。三个进程均实际记录 `DeviceType=Hal HardwareVertexProcessing=True`。宿主只提供 WinForms 窗口和线程服务。`D3D9GraphicsDriver` 创建设备、交换链和 320×192 渲染目标，`SetImageData` 上传 4×4 四色纹理，`DrawingContext` 缩放绘图，叠加 alpha 128 矩形，再绘制到屏幕并调用 `Present`。
- 验证从 GPU 渲染目标调用 `GetImageData` 经 `GetRenderTargetData` 取得像素。七个定位点检查纹理、背景和混合，三个进程的 245,760 字节原始帧逐字节一致，SHA256 为 `BD350E8324DBF4291A6C0A08E7A1163888C0B5640281B861656AEBA2F9246ACA`。截图是渲染目标读回，未对物理显示器拍照。没有 CPU 光栅化整帧上传。
- 降级后的 Direct3D9 引用 mscorlib、System、System.Core、WindEngine、Legacy 和 ILBackport.Desktop。检查启动目录及加载的程序集，无 SharpDX。`out\dx-73854ccf996c4d518793859a3e17a962` 下保留两份探针日志、现代与两种旧宿主的 `abgr.bin`、`readback.png` 和日志。
- 仅验证本例用到的常规纹理与透明混合。Core 为 165 类型、1376 方法的子集，移除了 2D 字体及文本接口。驱动保留 109 类型、506 方法，其中 `SubmitTriangles`、`DrawMeshCore`、指定重载的 `SetRenderEffectConstants` 和 `SetShaderConstants` 明确抛出 `NotSupportedException`。锁定读回适配支持 RGBA8888、BGRA8888。未验证其他像素格式、丢失设备、3D 或 MSAA。完整引擎及 Flipside 窗口还没有改用这个原生驱动。

### 工程集成与故障回归

- 本地源 `out\feed\ILBackport.Build.0.1.0.nupkg`，本次 SHA256 `476D537DD13D61E89197C3B66134E57A216611D9D6D0E9515417CF01F1A68A09`。在独立 NuGet 缓存中向真实项目副本加入 `PackageReference` 和 `ILBackportTarget`，没有向公共源发布。Core、Flipside.Game 仍为 net10.0，图形库为 net10.0-windows。Flipside 的现代构建器生成 1054 项资源。DLL 转换留在独立目录。关闭转换和开启转换的三个现代 DLL 哈希一致。测试固定源码快照的提交号，避免外层仓库提交导致现代程序集版本变化。
- 先按原始 ProjectReference 图构建 Core，后端核对本地复制的现代 Core、上游原始 DLL 及降级输出清单。转换器检查输入 IL、配置、工具、目标框架和配套依赖的 SHA256。首次三项转换，重复构建三项缓存命中。设计时跳过。改驱动配置只重跑驱动，改工具运行配置后全部重跑，增删测试游戏类型后分别重新转换游戏。旧产物被篡改且禁用依赖构建时 MSBuild 明确失败，删除旧驱动 DLL 和成功清单。恢复构建后重做两项。缺失输出自动重建。移除互操作许可时因 calli 等未支持指令失败，恢复正确配置后通过。
- 从包生成的 net35 目录直接编译两种位数的 WinForms 宿主，再次通过同一整帧哈希。另用包输出的 Flipside.Game、Legacy、Levels 编译 CLR 2 游戏宿主，第一关第 180 帧校验 `AFA15D6E`。这次游戏检查是独立的逻辑回归。`test-protocol.ps1` 也通过托管指针、异步、切片、内联数组和默认接口回归。
- 证据位于 `out\build-4b0ebede252b485185babad27ab823c6`。可查 `first-dx.log`、`cached-dx.log`、`stale.log`、`rejected.log`、`final.log`、`game35.log`、`x86.log`、`x64.log`。本次最终 Core 的 SHA256 前缀为 `49CA0189`，驱动为 `1063B262`，游戏逻辑为 `9CF5230C`。重新转换会生成新 MVID，以本次生成的 `build.json` 为准。

## 2026-12-14 Flipside 实际窗口三圈单人赛

- 本地 ILBackport `5f44df0` 的宿主与 `0ab25b9` 的输入脚本，Flipside `ece3405`，WindEngine `920d3261`。在 Windows 上用 `.\build.ps1` 重新编译两个项目并转换 .NET 10 产物，再运行 `.\test-play.ps1 -SkipBuild`。游戏项目编译引用 `WindEngine/0.1.0-dev.90`，实际运行引擎为相邻仓库的降级 DLL。后续单独验证的上游 Direct3D9 版本不在本次游戏中。
- 实际启动 `out\win35\Flipside.exe --window-test <全新目录>`。CLR 2.0.50727.9188，64 位，.NET Framework 3.5。EXE 及随进程加载的十个本地 DLL 均为 v2.0.50727。包括 Flipside.Game、WindEngine、WindEngine.Platforms.WinForms、Levels、Legacy、SharpDX 2.6.3、SharpDX.Direct3D9 2.6.3、StbImageSharp、ILBackport.Png、ICSharpCode.SharpZipLib。EXE SHA256 为 `34A08A89E9942396DD5F72264DE3E220F463BD76E1EA0B6D4E80B90D3D7EEB48`，游戏 DLL 为 `CDB94AA6622AE836390A4DB81F0ABA8A947BF4989FB241821C4302B20A04D1EC`。
- 外部进程根据只读事件日志向游戏 HWND 发送 WM_KEYDOWN/WM_KEYUP。三次 Enter 经标题、模式、单人选关进入第一关，右键起步，在第 121 帧跳跃，随后左右转向 15 次。宿主按墙钟更新，`FrameScheduler` 以 25 Hz 执行比赛。驱动未调用游戏对象、调整时钟或写入结果。首轮轮询晚了一帧，未完成。改为窗口通知事件唤醒驱动后，两次独立测试都跑到相同的正常结算。
- 第 150、762、1358 帧进入前三圈，依次第四、第三、第二。第 1939 帧冲线第一，内部圈数变为 4，UI 显示 3/3。扣除 120 帧起步倒计时，比赛记录 1819 帧，即 **1:12.76**。第 1979 帧弹出 LEVEL COMPLETE，关卡和总分均为 **1354**。从比赛开始到结算约 79.15 秒，包含倒计时和结算延时。
- Esc 回标题，向窗口发送关闭请求，退出码 0。新进程重开同一目录，全新存档第一次写入的 `profile\records.txt` 共 15 行，首项 1819，其他 14 项为零。文件摘要重开前后一致。选关页第一关下方青色时间像素从 0 增至 1300，人工核对显示 1:12.76。第二次退出码 0。未读取或写入个人纪录，测试静音，未验证实际听感。
- 比赛的 550×400 画面由 `ArrayGraphicsDriver` 和游戏适配层软件合成，SharpDX 上传整帧后由 D3D9 放大到 1100×800 并呈现。每张 PNG 从 D3D9 后缓冲读回并逐点核对原始 RGB。最终运行证据位于 `out\play-029ec5282f4c4fc1b533b09fccdf00f5`，包括 `race\events.txt`、`race\10-complete.png`、`reload\03-single.png` 和 `sha256.txt`。
- 覆盖单人第一关、菜单、输入、结算和存档。旧版桌面宿主提供菜单与资源适配，沿用原版降级游戏 DLL 的物理、AI、赛道、计时、排名和绘制命令。未验证完整 Flipside.Client、联机、其他十四关的窗口完赛或手机实跑。

## 2026-12-14 编辑器内存、原版单文件归档和异步资源

### 测量与复现

在 Windows x64、.NET Framework 3.5 / CLR 2.0.50727.9188 上，对照 ILBackport `98baceb` 与 WindEngine `1492c99c` 的应用产物和优化后 `92cd218` 与 `df780783` 的产物。各用同一版外置探针。`wind-assets` 七个文件的名称和 SHA256 完全相同。随后在 ILBackport `520c638` 与 WindEngine `920d3261` 上验证完整功能，目录版和归档版首帧分别为 36,148,624 和 36,151,736 字节。下表保留引入归档和异步支持前的成对数据。

```powershell
.\test-editor.ps1
.\test-memory.ps1 -Directory out\editor35 -Trials 5 -Window
.\test-editor.ps1 -SkipBuild -Content
.\test-memory.ps1 -Directory out\editor-content35
.\build-standard.ps1 -SkipInput
.\verify.ps1 -SkipBuild -Standard
.\test-phone.ps1
```

- 将 `-Directory` 指向保存的旧版应用目录可用同一探针复测旧产物。已解包换绑的 WP7 目录不传 `-Window`。`time`、`assets`、`sessions` 和 `inventory` 各开独立进程，防止逐项验包、反射、记录多帧和大数组散列影响计时或驻留。
- `sessions` 每轮打开编辑器，更新并绘制一帧，输入“文”再绘制，检查回退字形，关闭并检查弱引用，共三轮。下表为 `GC.GetTotalMemory(true)` 的托管存活量估计，单位为字节。强制回收只在探针执行。

| 阶段 | CLR 2 原版 | CLR 2 优化后 |
|---|---:|---:|
| 进程基线 | 28,608 | 28,568 |
| 编辑器打开 | 5,407,680 | 3,950,056 |
| 首帧 | 95,411,344 | 36,148,616 |
| 编辑后 | 95,413,984 | 36,151,256 |
| 第三次关闭 | 844,200 | 844,160 |

三次关闭后编辑器弱引用均失效。优化后第二、三次打开的首帧均为 36,149,640 字节。WP7 程序集换绑到桌面 CLR 2，首帧从 95,407,704 降至 36,145,088，编辑后从 95,410,344 降至 36,147,728，第三次关闭前后两版均为 839,848。以上都不能推算真机峰值。

### 91 MiB 的来源

`inventory` 在编辑后从编辑器及资源缓冲池遍历可达对象，按引用去重，只列出至少 64 KiB 的基本类型数组。按 SHA256 和目录比对 `byte[]` 内容。原版共 22 个大数组、94,118,541 字节，优化后 16 个、34,854,897 字节。数组统计只计元素，堆内另有对象头、小数组、字体表、Unicode 数据等。这是已定位部分的下限。

| 主要持有者及内容 | 原版字节 | 优化后字节 |
|---|---:|---:|
| 四份活跃字体各一份 | 30,943,948 | 30,943,948 |
| 字体视图额外持有的六份完整副本 | 31,672,988 | 0 |
| 七页 `ArrayGraphicsDriver.Surface.Pixels` | 29,360,128 | 1,769,472 |
| 800 × 480 软件帧缓冲 | 1,536,000 | 1,536,000 |
| 压缩输入池及两份解码器 literals | 529,229 | 529,229 |
| 另一份字体缓冲 | 76,248 | 76,248 |

1. 原版 `ResourceManager` 的 `Payload.storage` 保留 CJK 19,484,784、Emoji 10,730,124、Latin 488,584 和 Arabic 240,456 字节。旧平台的 `NativeResidentBuffer.handle` 本身也落在托管数组中。CJK、Emoji 各再复制一次，正文和标签的 Latin、Arabic 各再复制两次。旧宿主按需选择 `FontAssetLoader(preferResidentStorage: true)`，让解压直接写入可由多个 FontFace共享的缓冲区，最后一个租约释放时使旧视图失效。只改这一步首帧降至 63,739,104 字节。
2. 先前的图集计数 28 MiB 已包含在托管堆，每页实际分配了 `int[1024*1024]`，不能再加一份显存。`CompactGlyphAtlases` 只为已用行和扩容余量分配空间。七页分别分配 96、64、80、64、32、48、48 行，逻辑尺寸和采样位置不变。字形继续增加时数组也会增长。没有采用会改变取样舍入的缩小页方案。
3. 两项合计首帧存活量下降 59,262,728 字节，即 56.52 MiB，约 62.1%。现代默认路径保留，两个开关只在旧示例启用。当前场景剩余大头为四份活跃字体，合计 29.51 MiB。没有裁字、替换字体、禁用回退或保存预解压文件。

`assets` 独立测试按原始字体租约逐个加载，避免同时持有四份字体。挂载两个目录后 252,416 字节，创建帧缓冲后 1,789,776，初始化 `FontCatalog`、Unicode 及语言表后 2,595,824。CJK 解压后回收前后分别为 40,707,336 和 22,479,248，Emoji 分别为 24,097,848 和 13,724,592。归还所有字体租约后 2,994,216，关闭后 748,568。各阶段是独立进程中各时点总量，不应叠加到首帧。

### 首帧用时与进程开销

`time` 不主动回收，从 `Assets.Create` 前计时到第一次 `Update`、`Draw` 结束。五个独立桌面进程首次打开中位数从 1,507 ms 变为 1,477 ms，范围分别为 1,496–1,581、1,451–1,580 ms。进程内再开一次中位数从 770 ms 变为 695 ms。WP7 桌面换绑三次中位数从 1,556 ms 变为 1,388 ms。结果受系统负载和文件缓存影响，未测冷启动到真实屏幕显示的延迟。

| 不主动回收的测量，中位数 | 原版 MiB | 优化后 MiB |
|---|---:|---:|
| 首帧后 `GC.GetTotalMemory(false)` | 111.51 | 46.35 |
| 首帧后进程专用字节 | 142.42 | 72.44 |
| 至首帧的进程峰值工作集 | 146.83 | 78.32 |
| WinForms 实际窗口测试进程峰值工作集 | 233.63 | 163.45 |

第一行包含尚未回收的对象，只是时点采样。最后一行另用 `WindEditor.exe --smoke` 启动三次，每 10 ms 读取进程计数器，覆盖 WinForms、CLR、D3D9 和编辑读回。工作集与专用字节有重叠，无法据此拆出显存或托管堆瞬时峰值。

### 单文件与异步路径

- 用现代 WindPack `content … full` 生成 `Game.content`，SHA256 为 `29B5566870D59044BF0FEA7AFC7958D97AD541C6531F0BE4AE1567A130CBAF19`。逐个核对两份原版目录和三个 bundle，归档格式不含构建用的 `.files`。单文件版 `out\editor-content35\WindEditor.exe` 和 `out\WindEditor-content-wp71.xap` 不带 `wind-assets`。验证追加写入中断后的恢复、损坏摘要、独立游标和流所有权。
- 桌面默认 `ResourceManager` 打开文件，3.5 的定位读兼容层只对独占的可定位只读流加锁、定位、读取并恢复游标。WP7 示例通过 `TitleContainer.OpenStream` 传入可定位流。现代文件路径继续使用 `RandomAccess`，旧目标不负责发布归档。
- 独立 `AppLoop` 驱动实际 `ResourceRef<FontStyle>.LoadAsync` 加载 Body 样式及字体依赖。两种包装下均验证了排队和加载中取消、重试、缓存命中及关停，另测跨线程取消等待。示例窗口启动仍为同步。尚未接通旧平台完整 `Application`、通用 TPL、定时和链接取消、完整执行上下文传播或真机后台 I/O。

### 端到端回归

- 目录和单文件两套分别验证 .NET 10、桌面 CLR 2、WP7 IL 桌面换绑。69 项长度及解压后哈希、20 个 Zstd 帧和 3 组指标通过。回退字形 37/770/9544/886 一致。原有五帧 SHA256 仍为 `5804BCA10B62AE72174F0E702D36E914AA67D99058ED85D5A1CC1C3EF114F918`。两版实际 WinForms 入口都通过拖选、输入、删除及编辑前后 D3D9 像素读回。
- 另外分五帧输入 160 个不同汉字，验证图集增长、清零回收、重新绘制。各阶段跨运行时哈希相同。清空后字形重新排布，同一运行时重建前后有 1,143 个通道字节变化，最大差 2，现代基准也如此。独立 TIFF/PNG 42 例和 CFF2 通过。独立 COLR v1 渐变仍有一个通道字节差 1，不影响主 UI 比对。
- .NET 10 的 `--asset-lifetime --asset-readback-endian --ui-layout --ui-routing --graphics-2d --app` 共 55 项通过。另测现代归档、资源包、压缩及应用隔离。桌面文本、1,009 张 PNG、五种 TrueType、30 个表面、6 项图集检查、MP3 与 Flipside D3D9 均通过。代表性回放 5,285 行和完赛 3,021 行摘要前缀仍为 `C8B6C3B6`、`9D52670F`，包含 .NET Standard 2.0 回放。
- 两套编辑器 XAP 均完成 WP7.1 SDK 引用检查、解包和桌面换绑。Flipside WP7 游戏程序集换绑后 15 条赛道共 4,800 帧及捕获画面一致。XNA 宿主、设备流能力、内存上限、输入及显示尚无手机或模拟器实测。

## 2026-12-14 WindPack 目录与可编辑 UI

在 Windows x64 上使用 WindEngine `1492c99c`、ILBackport `1bf247e`，运行 `.\test-editor.ps1`，另用 `.\build-editor.ps1 -SkipBuild` 和 `.\test-editor.ps1 -SkipBuild` 复测 `b71d235` 增加的内存记录。可直接运行 `out\editor35\WindEditor.exe`，保留旁边完整的 `wind-assets` 目录。

### 包与读取路径

- `editor/pack.ps1` 用常规 `WindEngine.Pack.dll bundle` 从引擎及示例清单各生成一个目录。产物共七个文件，包含两份 WindCat4 目录、两份 `.files` 以及三个 WBundle3 文件。三个应用使用同一份产物。测试比较相对文件名、每个文件的 SHA256、bundle 文件名与实际摘要，并检查应用目录和解出的 XAP 中没有散装字体。
- 本次 `engine.catalog` 的 SHA256 为 `E3BB719A0C3D987B9CCB5193A95E6D864ACDCB0C7CDE6576C22A893416D443C4`，`editor.catalog` 为 `6950D77F80F97A8691045ACBEE408D0BFC27BE1E208CA3393B4D2CDFF9202C84`。测试以当次 WindPack 输出及其原有内容哈希为准。移走所有 bundle、保留目录的隔离副本启动会抛出指向 bundle 的 `FileNotFoundException`。
- `AssetMetadata.ReadCatalog`、`AssetPackage`、`ResourceManager`、`FontStyleLoader`、`FontCatalog`、`GlyphAtlas` 和 `UiTextInputNode` 均走引擎实现。`Editor` 无散装字体入口。文本框绘制后，正文样式有两个租约，Roboto、Noto Sans Arabic、Noto Sans CJK 和 Noto Color Emoji 各有一个。初始文本、Unicode18 和 OpenTypeLanguages 已加载并归还租约。此时才开始逐项核对全部资源。
- 对引擎 65 项和示例 4 项分别调用 `AssetPackage.Acquire`，逐项比对原始长度及解压内容的 SHA256。20 项是 Zstd 压缩资源，含 6 份字体。Noto Sans CJK 从 13,211,886 字节解压到 19,484,784 字节，Noto Color Emoji 从 9,791,113 到 10,730,124 字节。所有 payload 一致不代表已逐个执行所有类型的装载器。
- 现代路径保留 ZstdSharp。旧平台使用 `ILBackport.Zstd`，在 .NET 10 编译后严格降级。帧测试另以 ZstdSharp 逐字节对照 20 帧及三组 `layout_metrics`，通过 99 个带校验和的压缩样本及截断、容量不足和坏校验负例。支持 WindPack 的单帧、无字典解压。样式 JSON 兼容层支持单层字体、回退、调色板和行距，其他字段会报错，解析后仍经引擎校验。

### 绘制与回归

- 现代基准为 .NET 10.0.16，桌面 .NET Framework 3.5 使用 CLR 2.0.50727.9188。WP7.1 XNA 构建 `out\WindEditor-wp71.xap`，13 个程序集通过 SDK 引用检查。解包后换绑 11 个非宿主程序集，`TitleContainer.OpenStream` 改为桌面文件读取。未运行 XNA 宿主、手机或模拟器。
- 三次运行中，`A`、`م`、`中` 和 `😃` 实际选择的字体槽依次为 0、1、2、3，字形编号为 37、770、9544、886。断言了主字体缺字、简中及粤语的 TTC 选面、阿拉伯文光标方向、组合字符和汉字宽度。宽度 180 像素时换行四行，高度 150.5 像素。
- 初始、选择、覆盖、组合字符编辑与历史操作后输入阿拉伯字、剪贴并打开菜单五帧合并 SHA256 为 `5804BCA10B62AE72174F0E702D36E914AA67D99058ED85D5A1CC1C3EF114F918`。三次输出逐像素一致。WinForms 实际窗口处理拖选、点击、键入和删除，D3D9 读回 RGB 与数组帧一致。截图见 `out/editor35/initial.png` 和 `edited.png`。
- 独立字体编解码夹具与应用分开。42 个 TIFF/PNG 位图用例和 CFF2 结果一致。独立 COLR v1 渐变的 51,200 字节中仍有一处舍入差异，偏移 14,796 的现代值为 7，旧目标为 6。主 UI 比较没有容差。
- 运行 `.\build-standard.ps1 -SkipInput`、`.\verify.ps1 -SkipBuild -Standard` 与 `.\test-phone.ps1`。文本摘要 `14D93F9D`、1009 张 PNG、五种 TrueType 字体、30 张绘制表面、6 次图集检查、MP3 和 Flipside D3D9 均通过。代表性回放和第一赛道完赛的摘要前缀为 `C8B6C3B6` 与 `9D52670F`。WP7 游戏程序集在桌面换绑后 15 条赛道共 4800 帧及捕获画面一致。本轮 .NET Standard 2.0 只复测游戏，未运行编辑器或重跑 147799 帧全程。
- 现代 WindEngine.Tests 中 `--asset-lifetime`、`--asset-readback-endian`、`--ui-layout`、`--ui-routing`、`--graphics-2d` 合计通过 42 项。另单独调用编译后测试程序集中的 `AssetStorageTests.Portable`、`ResourcePackageTests.Run`、`PipelineTests.Compression` 和 `ApplicationTests.Isolation`，验证现代单文件归档、资源租约、压缩和异步应用隔离。
- `Probe.exe --heap` 在单独的桌面进程里测量，避开逐项解压检查和保存帧的影响。打开后执行一帧再强制回收，CLR 2 和手机程序集桌面换绑分别保留 95,411,856 和 95,408,256 字节托管内存，约 91 MiB。编辑一字后均约 91 MiB，图集计数为 28 MiB。此处使用 `GC.GetTotalMemory(true)`，不含显存、运行库及进程其他开销。手机端启动峰值与可运行性未知。
- 本节记录的是优化前基线，当时旧目标尚未移植单文件 `Game.content`、应用循环 `LoadAsync`、SVG 字体或通用 JSON 库。WP7 需显式提供可定位的流。Flipside 仍使用自己的资源适配与内嵌文本表，本次新目录由编辑器验收。

## 2026-12-14 早期独立字体 UI 基线

使用 WindEngine `2e0d853b` 的现代引擎和 ILBackport `4952bc9`。在 Windows x64 上从 `.\test-editor.ps1` 重新构建并执行。现代基线为 .NET 10.0.16，.NET Framework 3.5 使用 CLR 2.0.50727.9188。另用 Windows Phone 7.1 与 XNA 引用构建 `WindEditor-wp71.xap`，12 个程序集通过 SDK 引用检查。手机测试在解压副本中换绑 10 个非宿主程序集，将 `TitleContainer.OpenStream` 改接桌面文件读取。两个 XNA 宿主程序集没有在桌面运行。没有真机或模拟器实测。

- 桌面和手机均从同一份现代 `WindEngine.FontSmoke.dll` 严格降级，无排除成员。`FontFace` 读取 Roboto、Noto Sans Arabic、Noto Sans CJK TTC 和 Noto Color Emoji。主字体缺字断言、语言表选面、原引擎塑形、图集分配、控件焦点、鼠标命中和键盘编辑均有运行时检查。五个时刻依次为初次绘制、选区、中文覆盖、组合字符删除与历史操作后输入阿拉伯文、剪切粘贴后展开右键菜单。
- 各环境五帧 800 × 480 原始像素合并 SHA256 均为 `2583D60C5972E8B42C429C910DCA2471DA49AC587E378CB1D7E8698376FB70E8`。以 1/64 像素计，阿拉伯文首尾光标横坐标为 4309 和 0，组合字符宽度 1086，两个汉字宽度 4096。180 像素约束下换行为四行，总高 9632。每帧图集分配 16 MiB。桌面另用 WinForms 事件执行拖选、单击、输入和删除，编辑前后 D3D9 读回与数组帧 RGB 完全一致。截图为 `out/editor35/initial.png` 和 `edited.png`。
- 42 个 sbix TIFF/PNG 用例覆盖 Deflate、PackBits、LZW、传真编码和损坏数据回退。位图和默认 CFF2 重叠轮廓的遮罩合并 SHA256 均为 `C247A8DB4CFD7BA8E00E99F96D293A84926D84A31D1EB2FA8DF3D32901309BBB`。单独的 COLR v1 渐变帧有一处差异，51200 字节中偏移 14796 在现代为 7，在两个旧目标均为 6。测试记录差值，仅允许一个通道相差一级。主示例与位图、CFF2 的比较要求完全一致。旧版加载 SVG 字体须显式拒绝。
- Stb 转换保留原始轮廓分派，包含 78 个方法和七个内存操作契约。只读列表转接测试验证可读、实时更新及禁止外部写入。`Nodes` 测试验证单元素指针写回，指针保存到静态字段的反例被拒绝，原输出保持不变。
- 这一版曾从 `Legacy.dll` 读取 Unicode 与语言数据，从应用目录读取字体。上方的 WindPack 验收已替换这条示例路径。
- 运行 `.\verify.ps1 -SkipBuild -Standard` 与 `.\test-phone.ps1`。五种 TrueType 字体的字形与图集摘要、1009 张 PNG、文本、MP3、Flipside D3D9 读回和回放均通过。.NET Standard 2.0 复测原游戏回放，未运行编辑器。CLR 2 本轮另跑 15 场双人录像到完赛，147799 帧与此前保存的现代全程基线 SHA256 一致，值见下文。WindEngine 现代项目的 UI 布局、路由和二维绘制共通过 36 项，另运行字体性能样例。

2026-12-14，Windows x64。游戏源码提交为 `ece340515f2eb1c4609591e629e59a656b3f8e77`，WindEngine 包版本为 `0.1.0-dev.90`。编译工具为 SDK 11.0.101。基准运行时为 .NET 10.0.16，旧版为 CLR 2.0.50727.9188，.NET Standard 2.0 类库的测试宿主为 .NET Core 3.1.27。

## 历史全赛道基线

下表记录此前仅转换 FrameScheduler 时的完整回放。新后端的本次复测范围见文末。

.NET Framework 3.5 版在演示赛道和 15 条可玩赛道各跑 300 帧。随后使用游戏仓库的双人输入录像分赛道执行 .NET 10 和 CLR 2.0 回放，共 147799 帧。每条赛道的文本输出逐字节一致，包含每帧的比赛校验值和抽样绘制指令数量。第一关另按原仓库 ReplayChecks 的常量核对，第 2 至 15 关的完赛字段与对应的 JSON 记录一致。未比较原项目内部的车轮轨迹 SHA256。

表中胜者为游戏内部的座位编号，0 对应玩家一，1 对应玩家二。分数采用 RaceSession.LevelScore。

| 赛道 | 帧数 | 胜者 | 分数 | 最终校验值 |
| ---: | ---: | ---: | ---: | --- |
| 1 | 2660 | 0 | 1331 | 239D3D68 |
| 2 | 25569 | 0 | 0 | 0DA22188 |
| 3 | 1793 | 1 | 0 | 2535F836 |
| 4 | 10964 | 1 | 0 | F968FC98 |
| 5 | 13335 | 1 | 0 | 21196DBB |
| 6 | 21678 | 0 | 0 | C81B3A44 |
| 7 | 3532 | 0 | 870 | 5B230656 |
| 8 | 11056 | 0 | 0 | 449A442D |
| 9 | 7842 | 1 | 0 | 64130A8A |
| 10 | 6575 | 0 | 0 | 5B9B5840 |
| 11 | 13291 | 1 | 0 | F66D8166 |
| 12 | 5784 | 0 | 431 | BE618A77 |
| 13 | 4250 | 0 | 753 | 8163795A |
| 14 | 6764 | 1 | 0 | CFB7EEAB |
| 15 | 12706 | 0 | 0 | 7B3B1E63 |

## 早期两个后端的复测

本次以 WindEngine 提交 `1fec696` 构建的 net10.0 引擎为输入。提交 `9608c1b4` 增加旧平台字体入口和构建选项，现代引擎源码保持不变。原项目 net8.0 和 net10.0 均构建成功。现代引擎的输入、二维图形与 UI 布局测试共通过 36 项。编译器处理了 39 个默认接口方法。所有计数都来自转换报告，类型数含模块伪类型。

| 目标 | 通过的顶层类型组 | 含嵌套的类型数 | 方法数 |
| --- | ---: | ---: | ---: |
| .NET Framework 3.5 | 430 / 751 | 557 | 4292 |
| Windows Phone 7.1 | 431 / 751 | 558 | 4295 |
| .NET Standard 2.0 | 329 / 751 | 408 | 2618 |

- 命令行直接指定 `wp7`，只提供手机引用和 Legacy 时，严格转换报告有 210 组直接阻塞和 233 组传递阻塞。启用 `profiles/wind.wp7.json` 的映射、成员裁剪、缓冲区替换、调用重定向和依赖后，仍有 124 组直接阻塞和 196 组传递阻塞。两次严格转换均返回 1，没有输出引擎 DLL。上表是兼容子集的结果。分母包含编译器生成的内联数组定义，WP7 报告的 `OmittedMembers` 列出 59 项裁剪。Flipside.Game 使用独立的关卡适配配置，转换得到 144 个类型、1225 个方法。
- 桌面和标准版本在演示场景及 15 条赛道中各跑 300 帧。三种运行时的 5285 行输出 SHA256 均为 `C8B6C3B6DDCCD2C197C7782FCD352D9E5A4DE8B6FA3E6585417580F035EAF094`。第一关双人三圈回放 2660 帧，最终校验值 `239D3D68`，3021 行输出的 SHA256 均为 `9D52670FE9230D65539E2599705D716908CF6889DCFB27DDB8A921FA55EBC8A2`。
- 完整完赛基线由 .NET 10 顺序执行全部 15 份双人录像生成。字体接入后，CLR 2 版按赛道并行执行同一回放程序，与已记录的基线对照。按编号合并并仅保留一次共同的两行数值自检后，147799 帧共 167568 行的 SHA256 均为 `4EF4A276919CAEBCB7E30FA323BA63C0294FCAB8264BCB6E3CAD4D29E375BFDB`。胜者、帧数、分数和校验值与上表一致。标准版仅复测第一份完赛录像，手机换绑版仅跑短回放。
- PEVerify 检查了桌面游戏、回放、引擎、兼容库、关卡、WinForms 后端及独立的协议测试程序集。`test-protocol.ps1` 覆盖挂起和异常、切片和装箱列表写回、按签名重定向静态重载、拒绝签名不匹配的重定向并保留旧文件、成员排除、默认及自定义接口分派、泛型默认实现、内联数组复制和越界、结构体动态长度 stackalloc 与 UTF-8 静态数据。`test-engine.ps1` 实际加载桌面版 556 个类型，与 .NET 10 比较视口、输入接口、MTRand 复制和状态恢复，随机序列摘要 `87CF79D3`。
- 另一个 .NET 10 测试程序集只在输入端使用 `/unsafe+`。测试包含固定数组的起点和负偏移、原位异或、下标求和、动态栈分配、`NativeMemory.Alloc/Free` 的 `try/finally` 及越界。转换后的五个方法在桌面和手机换绑环境通过 PEVerify 并执行。另测将指针转为整数的程序，编译器拒绝输出。`Half` 转换覆盖零、正常值、次正规值、无穷与 NaN。
- `NativeResidentBuffer` 测试在嵌套切片写入并从原缓冲区和流读取，再复用资源，验证旧视图和旧流抛出异常，新视图仍可读，释放后新视图也失效。
- `ArrayGraphicsDriver` 实测矩形、透明叠加、裁剪、状态恢复、纹理上传、子图缩放、离屏目标、回读、三角形和线条。32×24 测试图的 FNV 校验值在 .NET 10、CLR 2 和手机换绑版均为 `FA599030`。还检查了带偏移的直通 Alpha 位图、相机投影和反投影、屏幕射线和常量缓存的切片及失效。
- 三个环境中的 `ImagePixels.TryDecode` 从带偏移的数组缓冲区读取 Flipside 的全部 1009 张 8 位 RGBA PNG。尺寸和解码像素合并得到相同的 SHA256 `E3AA86EF32172E8A3EB9EB193B72C8E8CA0EB03F0273FE3F52174A5DBE469388`。软件光标也按像素检查。额外的五个样例验证 1 位和 4 位灰度、2 位索引色、RGB 透明色键和分块存储的灰度加 Alpha 图像。旧平台解码器拒绝截断、IHDR CRC 错误、zlib Adler-32 错误等输入。原文件 `empty.png` 的 IDAT CRC 与数据不符，保留源文件并容许该类 CRC 差异。未验证其他图像格式。
- `test-engine.ps1` 检查 Unicode 字素边界、组合字符、代理对、旗帜及 ZWJ 序列、规范化、括号镜像、希伯来文混排、泰语及缅甸语分词、编辑时按字素删除、撤销、重做与密码掩码。文字摘要在 .NET 10、桌面 CLR 2 和手机换绑环境均为 `14D93F9D`。单字形与图集的对照结果见下节。完整 UI 尚未通过转换。
- 桌面 ZIP 在独立目录解压后运行了隐藏窗口测试。SharpDX Direct3D 9 完成 10 次呈现，单人推进 176 帧，分屏推进 155 帧，分屏校验值 `1C0D4191`。验收覆盖 800×480 等比缩放、黑边输入、恢复尺寸、菜单、暂停及继续。测试读取 D3D9 后备缓冲区，在每个逻辑像素中心核对 RGB，并保存七张截图。独立解压和构建目录中的七张截图与接入新驱动前的对应截图逐字节相同。声音静音，未测听感或帧率。
- `build-wp7.ps1` 使用 Windows Phone SDK 7.1 的 mscorlib 2.0.5.0 及 XNA 手机引用库编译，验证 XAP 清单所列的十二个程序集。`test-phone.ps1` 逐个核对包内 1009 个 PNG 与原文件的 SHA256，从 XAP 提取十个非界面 DLL 后在副本上换绑桌面 BCL，将 TitleContainer 文件读取、DTD 设置与带布尔引用的 Monitor.Enter 映射到桌面等价调用。在 CLR 2 上加载手机配置生成的 557 个引擎类型，复用桌面宿主和手机解码器，对照上述 4800 帧回放及七张 D3D9 截图。没有在手机或模拟器执行 XNA 入口。仍需测部署、触控、硬件返回键、实际内存、帧率、音频和独立存储。

## 早期独立 TrueType 与图集测试

- `profiles/truetype.json` 选择 StbTrueTypeSharp 1.26.13 的 net8.0 程序集中的方法闭包。桌面和手机均经 1048 处改写得到 18 个类型、48 个方法。配置使用七项内存函数映射和一个 TrueType 复合字形递归重定向。指针转换覆盖字段、二级指针、结构体数组、栈缓冲、静态初始化数据、扫描线与边排序。独立的 `Nodes` 测试检查负偏移、别名、跨方法借用、越界、对齐与释放。转整数样例被拒绝，旧 DLL 哈希不变。
- `test-fonts.ps1` 分别用 NuGet 原版 Stb 的 `stbtt_MakeGlyphBitmap` 和旧平台的 `TrueTypeRasterFont` 渲染同一批字形。只有现代基准使用 unsafe。旧平台的独立入口负责字体目录、字符映射表选择及像素边界，字形索引和水平度量查询、TrueType 轮廓解码、曲线细分、排序和扫描线填充均调用从原 DLL 转换的方法。
- 夹具为 Roboto Variable 默认实例及 Noto Sans 阿拉伯文、孟加拉文、天城文、缅甸文。测试包含复合字形与空格，使用 13、36 和 128 像素的字号，覆盖新旧两套扫描线算法。合计 264 组记录、234 个非空蒙版、30 张 1024×160 合成帧，覆盖率之和 28972113。原引擎 `GlyphAtlas` 另有六组验证，检查超大矩形拒绝、同行打包、换行、满页和局部字形上传回读。
- .NET 10、CLR 2 和从 XAP 提取后换绑 CLR 2 的手机程序集输出相同。字形编号、尺度、度量、像素边界、Alpha 数据、合成帧和图集回读合并得到 SHA256 `B26DC385A1AF9E36C07761045ACFA6E06DE2DE2C7E046ADA305EC970A1224CB9`。两个旧平台版本的 Stb、字体入口、引擎和字体测试程序均通过桌面 PEVerify，手机检查使用换绑副本。编译现代基准时 Roslyn 对 net8.0 依赖使用 net10.0 的 System.Runtime，产生 CS1701 提示，基准实际执行成功。
- XAP 和桌面游戏均带字体 DLL，测试字体取自 WindEngine 测试目录，未打入游戏。Flipside 的菜单仍使用原有位图字形。覆盖范围为可信独立 TrueType 文件的默认轮廓，尚未打通 `FontFace`、完整塑形、回退和 UI，也未验证 CFF/CFF2、彩色字体、字体集合或变体轴。手机的内存占用和光栅化耗时尚无真机数据。

## 第三方程序集

桌面和手机构建会对 SharpZipLib 1.4.2 的 `Inflater` 依赖闭包执行严格转换，得到 15 个类型组、28 个类型。桌面共 128 个方法，手机移除了三个不可用的异常序列化构造函数后剩 125 个方法。打包的 StbImageSharp 2.30.16 来自 `ImageResult` 及其依赖，显式裁掉四个入口后通过严格检查，共三个类型、11 个方法。项目内的托管 PNG 解析器 `ILBackport.Png` 也从 .NET 10 IL 转换得到。三者均在桌面和手机换绑环境执行并通过 PEVerify。

下表单独记录引擎项目锁定的六个运行时 DLL 的转换情况。除 NLayer 外，这些数据来自没有指定入口和裁剪项的兼容子集扫描，与上述按入口打包的版本分开。两种配置得到相同的依赖类型组计数。`build-dependencies.ps1 -All` 会把不完整的库放在各自输出目录下的 `partial` 中。

| 依赖 | 通过的顶层类型组 | 验证范围 |
| --- | ---: | --- |
| NLayer 3.0.0 | 22 / 22 | 全部 53 个类型、256 个方法，已打包 |
| Markdig 1.6.0 | 41 / 329 | 子集，未验证文档解析 |
| StbImageSharp 2.30.16 | 5 / 13 | 子集，未保留完整解码器 |
| StbImageWriteSharp 1.16.7 | 5 / 9 | 子集，未保留完整编码器 |
| StbTrueTypeSharp 1.26.13 | 3 / 5 | 未指定入口的扫描结果，早期包保留 48 个方法，当前包保留 78 个方法 |
| ZstdSharp.Port 0.8.8 | 132 / 197 | 子集，未保留完整压缩和解压路径 |

NLayer 使用项目实际解析的 net8.0 输入，转换到两种旧环境后均为无签名副本。用 WindEngine 的 `Mp3MusicDecoder` 读取仓库中的 `mp3-mono-tone.mp3`，在 44100 Hz 下混合 8192 个立体声帧。左右声道相等，播放位置前进，单声道平方和乘 100 取整在三个环境中均为 4207。该测试检查解码和混音，未测试手机扬声器。Flipside 的游戏音频仍走平台适配层。

可单独运行 `.\test-fonts.ps1` 对照字体。复测可运行 `.\verify.ps1 -Standard`、`.\build-wp7.ps1` 和 `.\test-phone.ps1`。`.\verify.ps1 -AllFinishes` 可另行执行全部比赛。
