# ILBackport.Build 0.1.0

在现代构建机上使用 .NET 10 SDK、Windows CLR 2 和 .NET Framework 3.5 引用程序集。每个需要转换的项目直接引用本地构建包。

```xml
<PropertyGroup>
  <ILBackportTarget>net35</ILBackportTarget>
</PropertyGroup>
<ItemGroup>
  <PackageReference Include="ILBackport.Build" Version="0.1.0" PrivateAssets="all" />
</ItemGroup>
```

输出目录为 `bin/Release/ilbackport/<现代 TFM>/net35/<程序集名>/`。宿主直接编译为 3.5，使用此目录中的 DLL。原项目仍以 net10.0 或 net10.0-windows 构建。保留项目引用关系以便先转换依赖，再转换消费方。

内置配置适用 WindEngine e10c376 的 2D 子集、同版 Direct3D9 以及 Flipside.Game ece3405。其他项目默认使用严格转换，`ILBackportProfile` 可以指定自定义 JSON。设计时构建跳过转换。仅在受信任的桌面应用中使用原生互操作选项，详细限制见仓库验收记录。
