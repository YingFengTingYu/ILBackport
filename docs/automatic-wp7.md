# WP7.1 自动转换与验证

使用当前版本请引用 [ILBackport.Build 0.1.0-preview.22](https://www.nuget.org/packages/ILBackport.Build/0.1.0-preview.22)。WindEngine 从 `76c7fe3e` 起可在安装手机 SDK 引用的环境中直接运行 `pwsh ./tests/WP7Smoke/Build-Xap.ps1 -PhoneRefs <SDK引用目录>`，无需准备本地包。详见[公开版验证记录](../VALIDATION.md)。下文记录发布前的工作树和本地版本，复现旧构建时请使用对应提交。

2026-12-16 在 Windows 上验证。WindEngine 工作树为 `codex/wp7-stock-core` 的 `d2db6a6d`，Core 源码与 `3ff6e120` 相同。ILBackport 的转换器、运行库与构建目标截至 `173d0e3`，还原及游戏回归脚本更新到 `194e450`。本地包 `ILBackport.Build 0.1.0-preview.22-local` 未发布。

## 工程入口

常规 `net10.0` 类库可直接使用以下设置。WP7.1 SDK 路径通过环境变量 `WP71ReferenceAssemblies` 或构建参数 `PhoneRefs` 提供。

```xml
<PropertyGroup>
  <ILBackportTarget>wp7</ILBackportTarget>
</PropertyGroup>
<ItemGroup>
  <PackageReference Include="ILBackport.Build" Version="[0.1.0-preview.22-local]" PrivateAssets="all" />
</ItemGroup>
```

直接面向 `wp71` 的宿主也可使用这两个设置。宿主保留 SDK、XNA 引用和一个只用于构建的现代项目引用。在 WindEngine 中，这个引用是 `../../WindEngine/WindEngine.csproj`，带有 `ReferenceOutputAssembly="false"`、`BuildReference="false"` 和 `SkipGetTargetFrameworkProperties="true"`。宿主仅引用工具验证过的手机程序集。为访问内部绘制接口，工具只向转换副本写入宿主的友元声明。

原平台入口的 `Build-Core.ps1`、`Core.json` 和测试用的 `engine-full.wp7.json` 已删除。转换器不检查应用名或引擎类名。自动转换读取以下信息。

- MSBuild 提供项目引用，工具从还原产生的 `project.assets.json` 中选择活动框架的运行时资产，校验包、文件及程序集标识，按依赖顺序转换。
- IL 分析识别字节存储的分配和释放、数组与偏移、同步固定调用、流窗口及视图的读写和逃逸。跨程序集消费者可要求生产者为具体结构体生成经检查的字节访问。不兼容的布局、引用逃逸和无法证明安全的委托会使构建失败。
- 手机运行库和适配器声明其提供的类型和操作。按程序集、类型和签名匹配。文件定位读取使用可定位的流并恢复原位置。打包资源通过平台提供的 `TitleContainer.OpenStream` 获取。文件系统回退需要宿主明确提供可访问的目录。
- `ILBackportProfile` 和 `ILBackportSupport` 仍可用于高级覆盖。MSBuild 拒绝成员裁剪配置、异常占位方法和不安全输出。命令行历史实验可以单独运行。独立样例和当前手机入口均不依赖早期的 `profiles/wind.*.json`。

## 本地复现

在 ILBackport 工作树使用 PowerShell 7、.NET 10 SDK、CLR 2 和 WP7.1 SDK 引用。令 `$engine` 指向实验工作树，`$sdk` 指向包含手机 XNA 引用程序集的目录。以下示例使用该工作树已配置的本地 NuGet 源。每次覆盖同版本本地包后用新的还原目录。

```powershell
$engine = "$env:USERPROFILE/.codex/worktrees/wp7-stock-core/WindEngine"
$sdk = (Resolve-Path ./out/sdk/refs).Path
$feed = "$engine/artifacts/packages"
pwsh ./pack-build.ps1 -PhoneRefs $sdk -Feed $feed
pwsh ./test-build-phone.ps1 -PhoneRefs $sdk -Feed $feed
$env:NUGET_PACKAGES = "$PWD/out/wp7-check-$([guid]::NewGuid())"
pwsh "$engine/tests/WP7Smoke/Build-Xap.ps1" -PhoneRefs $sdk
pwsh "$engine/tests/WP7Smoke/Build-Xap.ps1" -PhoneRefs $sdk
$stage = "$engine/src/platforms/WindEngine.Platforms.WP7/obj/Release/wp71/ilbackport"
$core = "$stage/modern/bin/WindEngine/release_net10.0/WindEngine.dll"
pwsh ./test-phone-core.ps1 -Core $core -Feed $feed -PhoneRefs $sdk
```

独立编译 Core 时也可显式传 `-Assets` 指向该次还原的 `project.assets.json`。构建成功后查看 `$stage/phone/references.txt` 和 `WindEngine.dll.report.json`。失败时检查控制台的具体方法、IL 位置和依赖诊断。若已进入兼容性检查，完整报告保存为 `failed.report.json`。只有成功构建才可使用输出。普通 .NET 10 程序集仍位于独立目录。

## 实测结果

直接使用上述工作树的 WP7Smoke 构建脚本，首轮从空的宿主和测试项目输出及新 NuGet 缓存开始。以下日志路径相对于本地 `out/auto22/`，日志与二进制均未提交。

| 检查 | 结果 | 日志 |
| --- | --- | --- |
| 本地打包 | 运行库和手机端适配程序集对 SDK 引用校验通过 | `pack.log` |
| 独立类库 | 23 项通过。含跨程序集结构体、包名与程序集名不同、依赖缺失、歧义、标识错配、损坏恢复、设计时跳过、工具和覆盖配置失效、强制安全及失败后重试 | `test-build-phone.log` |
| 独立存储和视图 | .NET 10 与换绑 CLR 2 x86/x64 通过。拒绝带副作用释放、返回别名、开放委托和写回非法情况 | `detected-final.log` |
| XAP | WP7.1 的 mscorlib 2.0.5.0，校验 12 个程序集。外层 MSBuild 耗时 10.81 秒和 2.98 秒，第二次命中缓存，两个 XAP 哈希相同 | `xap-g.log`、`xap-g-incr.log` |
| 手机 Core 和独立调用方 | 25 项负例按预期失败。换绑 x86/x64 的 PVRTC1、PVRTC2、BC1、BC3 像素与 .NET 10 一致。Markdown、设置回滚、矩阵、结构体和字节视图通过 | `test-core-final.log` |
| WPR 0.2.21 | 通过源包、清单、12 份原始 DLL、两条独立资源流、14 个像素采样、左右触控及返回键检查 | `wpr4/result.log` |
| .NET 10 | 应用生命周期 11 项、资源生命周期 9 项通过 | `net10-app.log`、`net10-asset-lifetime.log` |
| CLR 2 | 应用正常挂接、未挂接、异常筛选和释放通过。Markdown 及 MP3/Ogg 共 40,960 个样本通过 | `guards.log`、`media.log` |
| Flipside.Game | 两条赛道跑到结算，5 个安装资源文件一致。现代包与直接输入的对照已并入脚本，另用赛道 1 复跑整套脚本 | `finalgame.log`、`stock.log`、`integrated-game.log` |

本地 NuGet 包的 SHA-256 为 `32526E917E3827852226F875DEE93EFCB12576A033119E7005B9AC731895AC78`。最终 XAP 的 SHA-256 为 `C0B70C3C99FF911F65BDC6AAA0B24666417435009FC5A84A338BB5243A26DE3F`。源码提交标识会进入程序集，重新提交后哈希可能改变。

### WP7.1 的实际覆盖

XAP 中的 Core 含 1,447 个类型和 13,483 个方法。报告中 759 个类型组全部通过，未阻断类型，未用异常体替换方法。手机的二进制接口发生变化。56 个返回 Span 的方法改为受检查的索引访问。9 项声明从转换副本中移除，包括两对 Pin/Unpin、私有句柄类型、分配与释放以及两个地址辅助方法。实际调用点转换为托管操作，报告列出 `SpanReturns` 与 `OmittedMembers`。独立调用方额外要求顶点记录的字节访问，工具为生产者多生成 4 个方法。

在新的离线 WPR 进程中安装同一 XAP，选择 WindEngine，点击 Play，等待第 60 帧后分别点按屏幕左右区域，按 Escape 返回。执行 `pwsh "$engine/tests/WP7Smoke/Test-WprResult.ps1" -WprData <本次数据目录>`。本次 637 次更新和 637 次绘制，两个触点横坐标 32 和 290，收到 Back。第 5 和 60 帧各 7 个样本均为 `FF302010 FF2040E0 FF40D020 FFD08040 FF20C0F0 FF804078 FFF5E67C`。画面由 XNA 绘制。测试覆盖打包的流和绘制示例，未在手机上运行完整 Flipside。

WPR 会改写程序集，包括等待、数值格式和 Mono 控制流修正。返回启动器后 WPR 报告加载上下文在 12 轮 GC 后仍未卸载。测试之间重启了 WPR。原版手机和微软官方模拟器未实测。桌面换绑另有 PEVerify 元数据警告 `0x801312a0`，对应接口的 `SampleCount` 常量，未出现 IL 验证错误。干净构建保留了现代 Core 的 `StreamDecoder.cs:335` CA2265 警告。

手机从还原的 Markdig 1.6.0 和 NLayer 3.0.0 包中分别选择 net462 和 net8.0 输入。预编译的 SharpZipLib、StbImageSharp 与 StbTrueTypeSharp 只提供所支持的子集。PNG、Zstd 解压和 JSON 由受限适配器提供。引用未支持的原库 API 会导致转换失败。未测试手机联网或网络服务。

### 桌面与 Standard

在可还原游戏依赖的 PowerShell 会话中运行 `pwsh ./test-native-game.ps1 -LastTrack 2 -WindEngine $engine -Flipside <隔离游戏目录>`。WindPack 在现代构建机上打包 1,054 项资源。没有转换 Builder。测试使用 Flipside.Game 的输入回放和真实结算，与窗口逐像素检查分开。

.NET 10.0.16 的游戏还原版本和直接用于转换的现代 Core、CLR 2.0.50727.9188 x86/x64、.NET Core 3.1.27 承载的 Standard 2.0/2.1 都得到相同的两赛道 SHA-256 `3B14D7B845237FE8461A4625572B80E061FF8FC8C613178D68477135B261C638`。Standard 两个目标均转换完整 Core 和游戏逻辑。2.0 的 57 个返回视图采用托管引用加长度，2.1 保留原生 Span。其他 Standard 实现未实测。覆盖完整生命周期后，原先用于精简测试的 `disposal-only` 逻辑及专用资源配置已删除。
