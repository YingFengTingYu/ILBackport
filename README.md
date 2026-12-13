# ILBackport

ILBackport 在构建时用 Mono.Cecil 重写 .NET 10 程序集，输出给 .NET Framework 3.5 或 .NET Standard 2.0 使用。当前端到端用例是 Flipside 的 Windows 本地比赛。运行时由目标 CLR 执行托管 IL，无需安装 .NET 10 或 IL 解释器。

## 运行 Flipside

在启用 .NET Framework 3.5 的 Windows 上解压 `out/Flipside-net35.zip`，双击 `Flipside.exe`。保留同目录的 DLL、`Flipside.content`、`levels` 和 `audio`。本地构建后也可直接运行 `out/win35/Flipside.exe`。

- 用鼠标选 Play、单人或双人、赛道。Enter 选择默认项。
- 玩家一用左右方向键驾驶，上键跳跃。玩家二用 A、D、W。单人模式可用任意一组。
- P 或 Esc 暂停和继续。主菜单可切换平滑显示，右上角可控制音乐和音效。
- 本地版开放全部 15 条赛道。最快单人夺冠时间存入 `%LOCALAPPDATA%\Flipside35\records.txt`，与原版存档分开。

## 从源码构建

在 Windows 上用 PowerShell 7从仓库根目录运行。默认相邻目录为 `../Flipside` 和 `../WindEngine`，Flipside 按其 NuGet.Config 从 WindEngine 的本地包源还原。用 `-Flipside D:\path\to\Flipside` 可覆盖游戏目录。首次构建需要 .NET 10 或更高 SDK、.NET 10 引用包及运行时、Windows 的 .NET Framework 3.5 功能和 3.0/3.5 引用程序集。本次使用 SDK 11.0.101。

```powershell
.\build.ps1
.\out\win35\Flipside.exe
.\verify.ps1 -SkipBuild
```

`build.ps1` 先在原目录构建 Flipside.Game Release，读取还原结果中实际使用的 WindEngine 包。`-SkipInput` 可复用已有的 Release 及 obj 目录。默认构建将命令行工具放在 `src/bin/Release/net10.0`，将可运行文件和测试程序放在 `out/win35`。游戏代码和资源仍由原仓库提供，构建产物不进 Git。

## 执行验证

[本机验收记录和各赛道完赛结果](VALIDATION.md)

| 命令 | 检查内容 |
| --- | --- |
| `.\verify.ps1` | 重建，检查异步与切片，在有 PEVerify 的机器上检查 IL，启动隐藏窗口并对照 .NET 10 回放 |
| `.\verify.ps1 -AllFinishes` | 追加所有 15 份完整的三圈双人输入录像，耗时较长 |
| `.\verify.ps1 -Standard` | 同时构建 .NET Standard 2.0 版，使用本机 .NET Core 3.1 执行额外回放 |
| `.\test-protocol.ps1` | 单独将 .NET 10 异步和 Span 实例程序集转换为 CLR 2.0 IL |
| `.\build-standard.ps1` | 仅生成 .NET Standard 2.0 类库和回放驱动，使用 System.Memory 4.6.3 和 NETStandard.Library 2.0.3 |

标准回放对比 `RaceSession.Checksum()`，并在第一帧、每隔 15 帧和最后一帧记录绘制命令数及 HUD 的分界索引。演示场景及 15 条赛道默认各跑 300 帧。完整比赛使用 Flipside 自带的 `tests/Flipside.Checks/Fixtures/*.inputs`，对比每帧状态、完赛时间、胜者和比分。第一关另核对原项目固定的第 2660 帧、胜者 0、得分 1331 和最终校验值 `239D3D68`。窗口测试在 `out/smoke` 保存画面和 CLR 版本，测试时静音且不改存档。回放一致并不保证逐像素等同于 GPU 后端。

## 转换器

```text
dotnet ILBackport.dll input.dll output-directory core-ref-directory extra-ref-directory profile [netstandard2.0]
```

- 默认使用 CLR 2.0 的 mscorlib、System、System.Xml 和 3.5 的 System.Core、System.Xml.Linq。标准模式下两个引用目录分别包含 netstandard.dll 和 System.Memory.dll。
- 输出目录预先放置目标版本的 Legacy.dll。`net35` 模式保留全部输入类型，`flipside` 模式另需 Levels.dll，裁掉未使用的生成资源索引并绑定游戏的 XML 赛道加载器。`scheduler` 仅提取 WindEngine 的 FrameScheduler 和配置访问器。
- `src/Rewriter.cs` 重定向旧类库缺失或行为不同的方法，处理常量长度 stackalloc 和 init 写入。`src/Target.cs` 检查程序集身份、类型、成员及若干不支持的指针操作。该检查不等价于完整 IL 验证。
- `runtime` 用 `/unsafe-` 编译。3.5 的切片保留按引用访问的调用形式，底层使用 ArraySegment。对 List 的可写视图在桌面 CLR 上通过私有字段取得托管数组，需要完全信任。标准版使用 System.Memory。128 位整数运算和最多 256 位的非负中间值用于游戏的 Q76.52 定点物理。Wide 只服务于游戏用到的 BigInteger 子集。
- 3.5 的异步支持覆盖 Task、Task&lt;T&gt;、TaskCompletionSource&lt;T&gt;、Yield 和对应状态机协议，支持在同步上下文上恢复。完整 TPL、取消、ValueTask 和 ExecutionContext 的全部语义不在当前范围内。

## 移植边界

游戏物理、AI、排名、三圈规则、摄像机、插值和绘制列表来自转换后的 Flipside.Game.dll。WindEngine.dll 只包含提取出的调度器及其配置。旧平台窗口、资源适配、音频和软件绘制由 `flipside/` 提供。窗口使用 WinForms，精灵和菜单使用游戏原始素材，音频由 WPF MediaPlayer 播放。软件混合简化了光照和滤镜。没有移植整个 WindEngine 或原 Flipside.Client，也没有实现联机、触控、手柄、在线成绩和原版解锁流程。

当前未提供 WP7 输出。手机端仍需对应 SDK 的引用程序集和独立的窗口、音频、绘制与集合访问适配。此工具覆盖已验证的 IL 子集，任意程序集、现代运行时布局、默认接口实现、任意指针代码以及强名称重新签名仍有额外要求。
