# ILBackport

ILBackport 在构建时改写 .NET 程序集的 IL，让旧版 CLR 执行受支持的代码。可以保留类库原有的 .NET 10 构建，同时生成一份给 .NET Framework 3.5 应用使用的 DLL。

**`ILBackport.Build 0.1.0-preview.21`** 支持在 Windows 上将 `net10.0` 或 `net10.0-windows` 类库转换到 `net35`。构建机需要 .NET 10 SDK、CLR 2 和 .NET Framework 3.5 引用程序集。运行端需要 .NET Framework 3.5。

公开版附带实验性的 WP7.1 命令行工具和运行库。本分支的本地构建 `0.1.0-preview.22-local` 新增 WP7 自动转换。用 `pwsh ./pack-build.ps1 -PhoneRefs <SDK目录>` 生成包，把 `out/feed` 作为本地 NuGet 源。使用该版本的私有包引用，设置 `WP71ReferenceAssemblies` 和 `<ILBackportTarget>wp7</ILBackportTarget>` 即可尝试。详见[包内说明](build/README.md)。

桌面模式默认保留受支持的指针、`fixed` 和 `stackalloc`。用 `<ILBackportAllowUnsafe>false</ILBackportAllowUnsafe>` 选择托管转换。WP7 强制使用托管模式。

转换器支持为只读单值快照生成结构体字节写入方法。转换器能沿泛型方法调用识别具体类型，处理嵌套字段、枚举、非零填充和显式重叠的数值字段。部分带填充的泛型结构体会生成独立的具体类型，影响对外签名。跨程序集配置、布局变化和限制见[托管快照说明](build/README.md#managed-scalar-snapshots)。

## 试用

执行 `dotnet new classlib -n Scores -f net10.0`，在 `Scores/Scores.csproj` 的 `<Project>` 中加入以下内容。

```xml
<PropertyGroup>
  <ILBackportTarget>net35</ILBackportTarget>
</PropertyGroup>
<ItemGroup>
  <PackageReference Include="ILBackport.Build" Version="0.1.0-preview.21" PrivateAssets="all" />
</ItemGroup>
```

把 `Scores/Class1.cs` 替换为下面的代码。

```csharp
public static class Score
{
    public static int Limit(int value) => System.Math.Clamp(value, 0, 100);
}
```

在创建项目的目录执行 `dotnet build Scores -c Release`。项目的 `bin/Release/net10.0/Scores.dll` 保持原样。转换器将 `Math.Clamp` 调用改写为兼容实现，结果位于 `bin/Release/ilbackport/net10.0/net35/Scores/`。

在 .NET Framework 3.5 应用中引用该目录下的 `Scores.dll` 和 `Legacy.dll`。调用 `Score.Limit(123)` 应返回 `100`。部署时请携带 `build.json` 的 `Outputs` 中列出的 DLL 和运行库的许可证。

## 引用和配置

默认检查整个程序集。含有项目引用时，保留原来的 `ProjectReference`，为每个参与转换的项目单独启用包。在引用方通过 `ILBackportProfile` 指定 JSON 文件，例如 `{"Target":"net35","References":["Shared"]}`。这里的 `Shared` 是依赖的程序集名。构建会核对依赖的来源和哈希。

| 设置 | 用途 |
| --- | --- |
| `ILBackportTarget` | 设为 `net35` 启用，留空跳过。设计时构建自动跳过 |
| `ILBackportProfile` | 指定项目自己的 JSON 转换规则 |
| `ILBackportSupport` | MSBuild 项。用 `Include` 显式传入已有的 CLR 2 辅助 DLL，并在配置的 `References` 中列出程序集名 |
| `ILBackportClrDir`、`ILBackportRefDir` | 覆盖 CLR 2 与 3.5 引用程序集的查找目录 |

构建失败时先查看日志和生成的 `*.dll.report.json`，定位缺失的 API、IL 指令或依赖。只使用成功构建生成的文件。预览版只支持部分现代 API 和 IL 模式，默认拒绝强名称输入。反射、异步调度和原生内存布局仍需在目标运行时验证。

## 从源码构建

在满足上述条件的机器上使用 PowerShell 7。

```powershell
.\pack-build.ps1
.\test-package.ps1 -SkipPack
.\test-protocol.ps1
```

第一条命令将包写入 `out/feed/`。第二条从本地包读取并运行上面的示例，第三条检查转换规则和失败路径。

- [NuGet 使用说明（英文）](build/README.md)
- [命令行转换、类型筛选与指针规则](docs/conversion.md)，包括 WP7.1 和 .NET Standard 2.0、2.1
- [可选的应用集成测试](docs/integration.md)与[历史验收记录](VALIDATION.md)

## 许可

项目采用 [MIT 许可](LICENSE)。构建工具随附 Mono.Cecil 0.11.6，详见[第三方许可](build/LICENSE.Mono.Cecil.txt)。
