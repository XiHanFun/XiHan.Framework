来源：https://framework.docs.xihanfun.com/getting-started/installation

# 环境与安装

这一页说明使用 XiHan Framework 需要什么环境，以及三种取得框架包的方式各适合什么场景。读完它，你的机器就准备好了，可以进入[第一个应用](/getting-started/first-app)。

## 环境要求

| 项 | 要求 |
| --- | --- |
| .NET SDK | .NET 10 SDK 或更高版本。从源码构建框架时，用仓库 `global.json` 锁定的功能带 |
| 编辑器 | Visual Studio、JetBrains Rider 或 VS Code（C# Dev Kit）任选 |
| 操作系统 | Windows、Linux、macOS |
| Git | 从源码引用或验证未发布的改动时需要 |
| 外部设施 | 不需要。默认实现零外部依赖，数据库、Redis、消息代理在换 Provider 时才需要 |

检查 SDK：

```bash
dotnet --list-sdks
```

列表里有一行以 `10.` 开头即可。还没有安装时，从 [.NET 下载页](https://dotnet.microsoft.com/zh-cn/download) 安装 .NET 10 SDK。

::: tip 装了更新的 SDK
框架包以 `net10.0` 为目标。机器上同时装了更新的 SDK 时，`dotnet new` 默认用更新的目标框架，项目照样能引用框架包；想与本文档的示例完全一致，新建项目时加 `-f net10.0`。
:::

## 选择取得框架包的方式

> 图：三种取得框架包的方式：只用框架选 NuGet，要调试框架源码选源码引用，要验证没发布的改动选本地包源

| 方式 | 适合 | 代价 |
| --- | --- | --- |
| 从 NuGet 安装 | 只使用框架，不改框架源码。绝大多数项目 | 无 |
| 从源码引用 | 一边写应用一边调试、修改框架源码 | 首次构建要编译整个框架；要初始化规范子模块 |
| 本地包源 | 验证还没发布到 nuget.org 的改动，又想保持应用里是包引用 | 每次改动要重新打包 |

拿不准就选第一种。

## 从 NuGet 安装

一个最小的 Web 应用需要三个包：

```bash
dotnet add package XiHan.Framework.Profiles.Minimal
dotnet add package XiHan.Framework.Protocols.Http
dotnet add package XiHan.Framework.Kernel.Generators
```

| 包 | 作用 |
| --- | --- |
| `Profiles.Minimal` | 组合包：原语层、内核、ASP.NET Core 宿主、内存本地化 |
| `Protocols.Http` | HTTP 协议适配器：把操作契约映射为路由并发布 OpenAPI |
| `Kernel.Generators` | 源生成器：从 `[Operation]` 生成登记代码与 JSON Schema，只在编译期运行 |

要用哪些组合包、协议适配器与 Provider，见[组合包与选包](/getting-started/profiles)；全部包按领域列在[包参考](/packages/)。

`Kernel.Generators` 是开发期依赖：包里只有分析器资产，不进应用的运行时依赖。`dotnet add package` 会自动给它加上 `PrivateAssets`；手写项目文件时也要加，避免它随你的包传递给下游：

```xml
<PackageReference Include="XiHan.Framework.Kernel.Generators" Version="<版本>" PrivateAssets="all" />
```

### 多个项目统一版本

框架的全部包共享一条版本线，同一个应用里的框架包版本应当一致。解决方案有多个项目时，用 .NET 的[中央包管理](https://learn.microsoft.com/zh-cn/nuget/consume-packages/central-package-management)把版本写在一处：

```xml
<!-- Directory.Packages.props，放在解决方案根目录 -->
<Project>
  <PropertyGroup>
    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
    <XiHanVersion><版本></XiHanVersion>
  </PropertyGroup>
  <ItemGroup>
    <PackageVersion Include="XiHan.Framework.Profiles.Standard" Version="$(XiHanVersion)" />
    <PackageVersion Include="XiHan.Framework.Protocols.Http" Version="$(XiHanVersion)" />
    <PackageVersion Include="XiHan.Framework.Kernel.Generators" Version="$(XiHanVersion)" />
  </ItemGroup>
</Project>
```

各项目里的 `PackageReference` 只写 `Include`、不写 `Version`，换版本时只改 `XiHanVersion` 一处。

## 从源码引用

适合同时调试框架源码的场景。

1. 克隆仓库。日常开发在 `dev` 分支：

   ```bash
   git clone --branch dev https://github.com/XiHanFun/XiHan.Framework.git
   cd XiHan.Framework
   ```

2. 初始化规范子模块。`Plugins.Protocol` 从 `framework/spec/plugin/plugin.proto` 生成代码，构建整个解决方案时需要它，没有初始化会报 `plugin.proto` 不存在：

   ```bash
   git submodule update --init framework/spec
   ```

3. 应用项目以 `ProjectReference` 引用 `framework/src` 下的项目，源生成器按分析器引用：

   ```xml
   <ItemGroup>
     <ProjectReference Include="../XiHan.Framework/framework/src/XiHan.Framework.Profiles.Minimal/XiHan.Framework.Profiles.Minimal.csproj" />
     <ProjectReference Include="../XiHan.Framework/framework/src/XiHan.Framework.Protocols.Http/XiHan.Framework.Protocols.Http.csproj" />
     <ProjectReference Include="../XiHan.Framework/framework/src/XiHan.Framework.Kernel.Generators/XiHan.Framework.Kernel.Generators.csproj"
                       OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
   </ItemGroup>
   ```

框架源码打开了警告即错误与代码样式检查，构建时用仓库 `global.json` 锁定的 SDK 功能带；`dotnet` 找不到对应的 SDK 时会提示需要安装哪个版本。

## 用本地包源验证未发布的改动

把仓库打成包，放到本地目录作为包源，应用里仍是包引用。

1. 在仓库根还原、构建并打包（先按上一节初始化子模块）：

   ```bash
   dotnet restore framework/XiHan.Framework.slnx
   dotnet build framework/XiHan.Framework.slnx -c Release --no-restore
   dotnet pack framework/XiHan.Framework.slnx -c Release --no-build
   ```

   包写到 `framework/artifacts/packages/`，文件名形如 `XiHan.Framework.Kernel.<版本>.nupkg`。

2. 在应用的解决方案目录放一个 `nuget.config`，把这个目录登记为包源：

   ```xml
   <?xml version="1.0" encoding="utf-8"?>
   <configuration>
     <packageSources>
       <add key="xihan-local" value="../XiHan.Framework/framework/artifacts/packages" />
     </packageSources>
   </configuration>
   ```

3. 在应用项目里按「从 NuGet 安装」的命令添加引用，版本写本地包的版本号。

::: warning 本地包会进 NuGet 全局缓存
同一个版本号的包第一次还原后会缓存在 NuGet 全局缓存里，之后改了源码再打同版本的包，还原拿到的仍是旧的那份。反复验证时先清掉缓存里对应的包（`dotnet nuget locals global-packages --list` 查看缓存位置），或者每次打包用不同的版本号。
:::

## 安装命令行工具

`xihan` 是一个 .NET 工具：把 `graph`、`invoke` 等命令转发给应用的命令行宿主，从应用清单生成部署产物，并以 stdio 把框架的离线知识库提供给 AI 编码助手。按需安装：

```bash
dotnet tool install --global XiHan.Framework.Cli
xihan version
```

用法见 [xihan 工具](/agents/cli)。

## 版本与稳定性

正式版直接用 `dotnet add package` 安装；预览版与候选版（版本号带 `-preview.N`、`-rc.N`）要带 `--prerelease` 才能取到。

公开类型都带稳定性标记：`Stable` 在大版本内不破坏；`Preview` 与 `Experimental` 可能在小版本里调整，每次调整都在[更新日志](/changelog)写明怎么改。要求升级小版本时不改代码，就只用 `Stable` 的 API。分级的完整说明见[核心概念](/getting-started/concepts#稳定性分级)。

## 常见问题

### 还原时报找不到包

确认包源里有 nuget.org（`dotnet nuget list source`）。预览版与候选版只在带 `--prerelease` 时可见；手写 `PackageReference` 时版本号写完整，不能只写大版本。

### 构建框架源码时报 `plugin.proto` 不存在

规范子模块没有初始化。在仓库根运行 `git submodule update --init framework/spec`。

### 框架仓库里 `dotnet test` 报「运行 ComputeRunArguments 目标失败」

框架仓库的测试在本机一次只跑一个项目，直接 `dotnet test` 会被拦下。用 `pwsh -File framework/scripts/Test-Project.ps1 <项目>`，`-List` 列出能跑的项目。测试运行器是 Microsoft.Testing.Platform，由 `global.json` 启用，不要改回 VSTest 形式。

### 引用了框架包，`UseXiHan` 之类的方法找不到

这些是扩展方法，要 `using` 对应的命名空间：`AddXiHan` 与 `UseXiHan` 在 `XiHan.Framework.Hosting.AspNetCore`，`MapXiHanOperations` 在 `XiHan.Framework.Protocols.Http.Routing`。命名空间等于包 ID 加目录，从包名就能推出来。

## 下一步

- [第一个应用](/getting-started/first-app)：写一个操作并经 HTTP 调用它
- [组合包与选包](/getting-started/profiles)：Minimal、Standard、Full 各含什么
