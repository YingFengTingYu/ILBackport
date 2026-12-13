# ILBackport

在构建时用 Mono.Cecil 将现代托管程序集重写到 .NET Framework 3.5、Windows Phone 7.1 或 .NET Standard 2.0。目标机由原平台 CLR 执行 IL。转换器、运行库和游戏样例分开，编译器不包含游戏名或引擎类型白名单。

## 转换自己的程序集

在 Windows 上用 PowerShell 7 和安装了 .NET 10 引用包的 SDK 执行。ILBackport 自身运行于 .NET 10。下面的路径假设 WindEngine、Flipside 和 ILBackport 在同一父目录下。

```powershell
.\convert.ps1 .\Example.dll .\out\example35 net35
.\convert.ps1 .\Example.dll .\out\example71 wp7 -PhoneRefs .\out\sdk\refs
.\convert.ps1 .\Example.dll .\out\example20 netstandard2.0
```

命令构建编译器和相应的 `Legacy.dll`。先转换依赖，再通过 `-Reference` 传入已转换的 DLL 或为目标平台编写的适配 DLL。每种目标请使用独立的输出目录，避免覆盖其他目标的运行库。可以用 `-TypeMap @{ 'Source.Type' = 'Target.Type' }` 增补映射，用 `-Include` 指定入口类型并保留其静态依赖闭包，用 `-Exclude` 删除由适配器接管的类型。`-DropResources` 可显式去掉程序集资源。

默认严格模式会在有不兼容项时返回失败，输出 `*.dll.report.json`，不写本次 DLL。已存在的旧文件不代表本次成功。`-CompatibleOnly` 才会输出通过静态检查及传递依赖检查的类型组。每个顶层类型和它的嵌套类型视为一组，计数包含 `<Module>` 和编译器生成类型。报告列出可保留类型、直接阻塞的成员或指令，以及依赖了阻塞类型的其他类型。静态检查无法覆盖反射查找、运行时布局和程序语义。

```powershell
$engine = '..\WindEngine\src\WindEngine\bin\Release\net10.0\WindEngine.dll'
.\convert.ps1 $engine .\out\strict wp7
.\convert.ps1 $engine .\out\subset wp7 -CompatibleOnly -DropResources
.\convert.ps1 $engine .\out\clock net35 -Include WindEngine.App.FrameScheduler -DropResources
```

若直接调用 `dotnet src/bin/Release/net10.0/ILBackport.dll`，五个参数依次为输入 DLL、已有目标运行库的输出目录、目标核心库目录、扩展引用目录和配置 JSON 或目标名。`profiles/` 是引擎样例所用的兼容子集配置。`flipside/*.json` 单独指定游戏资源适配与数值映射。`verify` 子命令接受包含目标 DLL 的目录、手机引用目录和不带扩展名的程序集名列表。

## 构建与运行 Flipside

需要本地 WindEngine NuGet 包源和 Flipside 自带的 NuGet.Config。游戏逻辑按其项目引用编译，转换的引擎取自相邻 WindEngine 工作区的 Release 输出。可用 `-WindEngine` 和 `-Flipside` 覆盖路径。`-SkipInput` 复用两个项目已有的 Release 及 obj 目录。游戏代码和资源继续由原仓库提供。构建产物、SDK、NuGet 包都不进 Git。

### .NET Framework 3.5

启用 Windows 的 .NET Framework 3.5 功能，准备 3.0 和 3.5 引用程序集。脚本从 NuGet 获取固定哈希的 SharpDX 2.6.3，使用其中的 net20 版。安装 .NET 10 及 Windows Desktop 运行时用于编译资源。

```powershell
.\build.ps1
.\out\win35\Flipside.exe
```

也可以将 `out/Flipside-net35.zip` 解压到另一台具备 .NET Framework 3.5 和 Direct3D 9 的 Windows 机器，运行其中的 Flipside.exe。鼠标选菜单和赛道，Enter 选择默认项。玩家一用左右方向键驾驶、上键跳跃，玩家二用 A、D、W。P 或 Esc 暂停和继续，F11 切换全屏。本地开放 15 条赛道，最快单人夺冠时间保存在 `%LOCALAPPDATA%\Flipside35\records.txt`。

### Windows Phone 7.1

手机引用目录需包含 WP7.1 的 mscorlib 2.0.5.0、System、System.Core、System.Xml、System.Xml.Linq、System.Windows，以及 Microsoft.Xna.Framework、.Game、.Graphics、.Input.Touch。使用 SDK 的手机引用程序集。若已有英文 Windows Phone SDK 7.1 离线镜像，可用 7-Zip 提取引用，无需运行安装程序。

```powershell
.\get-phone-refs.ps1 -Iso D:\SDK\WPSDKv71_en1.iso
.\build-wp7.ps1 -PhoneRefs .\out\sdk\refs
```

输出为 `out/Flipside-wp71.xap`，XNA 入口为 `Flipside.Desktop.Phone`。触摸菜单，比赛时左右各三分之一控制方向，中间三分之一跳跃。分屏时上下半区分别控制两个玩家。系统返回键用于暂停、返回或从标题页退出。音乐和音效使用 XNA SoundEffect，记录使用独立存储。手机端图片按需展开，缓存上限 18 MiB。设备启动、触控、音频、内存和性能仍待真机或模拟器验证。

### .NET Standard 2.0

`.\build-standard.ps1` 生成类库和回放驱动，使用 NETStandard.Library 2.0.3 与 System.Memory 4.6.3。标准版的运行验证使用本机 .NET Core 3.1 宿主。

## 验证

| 命令 | 检查内容 |
| --- | --- |
| `.\verify.ps1 -Standard` | 重建桌面和标准版，检查异步、切片、默认接口、内联数组、MTRand 和视口，调用可用的 PEVerify，读回 D3D9 画面并对照 .NET 10 回放 |
| `.\verify.ps1 -AllFinishes` | 额外检查 15 份三圈双人输入录像 |
| `.\test-phone.ps1` | 在完成桌面验证和手机构建后，从 XAP 取出 DLL 和手机资源，换绑到 CLR 2，比较截图及 4800 帧回放 |
| `.\test-protocol.ps1` | 将独立的 .NET 10 测试程序集严格降级到 CLR 2 并执行 |
| `.\test-engine.ps1` | 对比 .NET 10 和降级引擎的输入接口、视口、随机数及状态复制 |

[测试环境、结果和限制](VALIDATION.md)

## 已覆盖的范围

- 旧平台的 Span 以 ArraySegment 保存视图和偏移，保留按引用写回。桌面 3.5 的 List 视图需要完全信任。WP7 将 List 映射到自有的托管序列，避开对私有字段的反射。标准版使用 System.Memory。
- 转换器重定向部分 BCL API，处理识别出的 stackalloc、静态字节数据和 init 访问器。内联数组使用独立字段与调用点索引分派，保留结构体值复制。简单默认接口方法迁移到静态辅助方法，本程序集内缺少实现的类型获得转发方法。跨程序集实现、复杂泛型约束和不能安全改写的 Span 别名仍有限制。
- 兼容库及两个后端均用 `/unsafe-` 编译。异步支持 Task、Task<T>、TaskCompletionSource<T>、Yield、部分 ValueTask 和对应等待协议。取消、调度、ExecutionContext 和完整 TPL 语义仍不齐全。数值库只为已覆盖的运算提供实现，Wide 限于非负的 256 位以内中间值。
- `WindEngine/src/platforms` 中的 WinForms 和 WP7 宿主使用引擎的 `IGraphicsDriverHost`、`IInputSource`、视口和帧调度器。Flipside.Game.dll 提供物理、AI、比赛、摄像机和绘制命令。`flipside/` 实现资源、菜单、存档、声音和软件混合。GPU 负责最终纹理或表面的缩放与显示。
- 当前尚无法严格转换完整 WindEngine。引擎样例明确启用兼容子集。`Application`、完整 `IGraphicsDriver`、部分 UI、字体、着色器和原生缓冲区等仍受现代 API、第三方依赖或指针操作限制。样例未移植原 Flipside.Client 的全部效果、联机和解锁流程。工具拒绝直接改写需要重签的强名称输入。
