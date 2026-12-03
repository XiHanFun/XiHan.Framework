来源：https://framework.docs.xihanfun.com/configuration/config-directory

# 配置目录与热更新

这一页讲宿主怎样装载一个挂载的配置目录：环境变量 `XIHAN_CONFIG_PATH` 指向哪里、目录里的文件按什么顺序装载、它们与 appsettings 和环境变量谁覆盖谁、文件改了之后哪些值会跟着变，以及容器里为什么要开轮询式文件监视。读完你能在本机模拟 Kubernetes 的 ConfigMap 挂载并看到热更新生效。前置知识是[配置模型与选项](/configuration/options)。

## 概念

镜像里的 `appsettings.json` 随镜像发布，改一个值就要重新构建镜像；环境变量能在部署时覆盖，但改了必须重启容器。Kubernetes 的做法是把配置做成 ConfigMap 挂成目录，kubelet 在 ConfigMap 变化后更新目录里的文件。应用要用上这一点，得知道去哪个目录找文件、按什么顺序装载、怎样监听变化。

框架把这件事收进宿主：`Hosting.AspNetCore` 与 `Hosting.CommandLine` 的 `AddXiHan` 在装配内核之前读环境变量 `XIHAN_CONFIG_PATH`，把那个目录里的 JSON 文件作为可重载的配置源插到 `appsettings.{环境}.json` 之后。应用代码不用管目录在哪，经 `IOptionsMonitor<T>` 读值，文件一变就反映出来；`xihan pack` 生成的部署产物会一并设置这个环境变量与挂载。

| 适合放进挂载目录 | 不适合 |
| --- | --- |
| 部署时才确定、运行中要调整的应用配置（开关、阈值、文案） | 口令、令牌、连接串：ConfigMap 不加密，放资源绑定或密钥库 |
| 按环境整份替换的配置文件 | 框架的 `XiHan:*` 选项想热更新：它们在装配时读一次，改了要重启 |
| 多个服务共用、随部署分发的公共配置 | 多个服务要同时、集中修改的配置：放配置中心，见[远程配置与密钥](/configuration/remote) |

### 配置目录的规则

| 项 | 值 |
| --- | --- |
| 环境变量 | `XIHAN_CONFIG_PATH`（常量 `ConfigurationDirectory.Variable`） |
| 缺省挂载点 | `/etc/xihan`（`xihan pack` 应用清单里 `config.mountPath` 的缺省值） |
| 查找规则 | 内核的 `ConfigurationDirectory.Resolve` |
| 装载方式 | 每个文件一个 JSON 配置源，缺文件不报错，文件变化时重载 |

`ConfigurationDirectory.Resolve` 找文件的规则：

- 只取目录顶层的 `*.json`，不进子目录；跳过以 `.` 开头的条目（ConfigMap 挂载放置的 `..data` 等）。
- `appsettings.json`（常量 `ConfigurationDirectory.BaseFileName`，不区分大小写）最先装载，其余文件按文件名的序数顺序随后装载，后装载的覆盖先装载的同名键。
- 环境变量为空、目录不存在时什么都不加，应用照常启动。

文件列表在启动时确定：运行中往目录里加的文件要重启才装载；已装载文件的内容变化触发 `IConfiguration` 的重载令牌，`IOptionsMonitor<T>` 随之更新。

### 配置源的优先级

目录里的文件紧接构建器里最后一个 appsettings 文件源（`ConfigurationDirectory.IsApplicationSettings` 认出的 `appsettings.json` 或 `appsettings.{环境}.json`）插入。`WebApplication.CreateBuilder` 与 `Host.CreateApplicationBuilder` 的配置源因此是这样叠放的：

> 图：WebApplication.CreateBuilder 与 Host.CreateApplicationBuilder 的配置源叠放次序：上面的覆盖下面的同名键

上面的覆盖下面的：挂载文件覆盖 appsettings；同一个键同时出现在挂载文件与环境变量里时，环境变量的值生效。`xihan pack` 把应用清单的 `shutdown.graceSeconds` 写成 Dockerfile 与 Deployment 里的环境变量 `XiHan__Kernel__StopTimeoutSeconds`，这个值因此不会被 ConfigMap 里的同名键改掉。构建器里没有 appsettings 文件源（应用清掉了默认配置源）时，目录里的文件追加在末尾。

## 快速开始

我们在本机模拟一次挂载：建一个目录放配置文件，用环境变量指向它，运行应用后改文件看结果。`BannerOptions` 沿用[配置模型与选项](/configuration/options#快速开始)的写法。

### 写端点

`AddXiHan` 的调用不用改，装载目录是它自己做的：

```csharp
// Program.cs
using Microsoft.Extensions.Options;
using Shop;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Profiles.Standard;

var builder = WebApplication.CreateBuilder(args);
builder.Services.Configure<BannerOptions>(builder.Configuration.GetSection(BannerOptions.Section));
// AddXiHan 先把 XIHAN_CONFIG_PATH 里的 JSON 文件插到 appsettings.{环境}.json 之后
builder.AddXiHan(xihan => xihan.UseStandardProfile());

var app = builder.Build();
app.UseXiHan();
// 读 CurrentValue 而不是在启动时缓存：挂载文件更新后返回新值
app.MapGet("/config", (IOptionsMonitor<BannerOptions> banner, IConfiguration configuration) =>
    new ConfigView(
        banner.CurrentValue.Banner,
        configuration["XiHan:Kernel:StopTimeoutSeconds"],
        Environment.GetEnvironmentVariable(ConfigurationDirectory.Variable)));
app.Run();

public sealed record ConfigView(string Banner, string? StopTimeout, string? ConfigPath);
```

### 准备目录并运行

::: code-group

```bash [Bash]
mkdir -p ./mounted
cat > ./mounted/appsettings.json <<'EOF'
{ "Sample": { "Banner": "Hello from mounted file" }, "XiHan": { "Kernel": { "StopTimeoutSeconds": 20 } } }
EOF
export XIHAN_CONFIG_PATH=$PWD/mounted
dotnet run
```

```powershell [PowerShell]
New-Item -ItemType Directory -Force ./mounted | Out-Null
'{ "Sample": { "Banner": "Hello from mounted file" }, "XiHan": { "Kernel": { "StopTimeoutSeconds": 20 } } }' |
  Set-Content ./mounted/appsettings.json
$env:XIHAN_CONFIG_PATH = "$PWD\mounted"
dotnet run
```

:::

`curl localhost:5000/config` 返回：

```json
{"banner":"Hello from mounted file","stopTimeout":"20","configPath":"/path/to/mounted"}
```

### 改文件看热更新

不停应用，把文件里的 `Banner` 改成 `Changed`，保存后再请求一次，`banner` 已经是 `Changed`。`stopTimeout` 改了也只是配置树里的值变了：内核在装配时已经读过 `KernelOptions`，停止超时仍是 20 秒。要以 Native AOT 发布这个示例，`ConfigView` 需要登记到 `JsonSerializerContext`，见 [JSON 序列化与 Native AOT](/common/serialization)。

## 详细用法

### 哪些宿主会装载

| 入口 | 装载 `XIHAN_CONFIG_PATH` |
| --- | --- |
| `Hosting.AspNetCore` 的 `WebApplicationBuilder.AddXiHan` | 装载 |
| `Hosting.CommandLine` 的 `HostApplicationBuilder.AddXiHan` | 装载 |
| 内核的 `IHostApplicationBuilder.AddXiHan`（命名空间 `XiHan.Framework.Kernel.Hosting`） | 不装载，宿主自己决定，写法见[扩展与二次开发](#扩展与二次开发) |

两个宿主包的做法相同：先装载目录，再在内核登记缺省选项之前登记启动 Banner 的选项，最后调用内核的 `AddXiHan`。所以挂载文件里的 `XiHan:*` 键与 appsettings 里的一样，在装配时就能被框架读到。

### 热更新的流程

> 图：ConfigMap 改动传到应用的路径：轮询式文件监视发现变化，重载令牌通知 IOptionsMonitor；框架选项不在这条路径上

每个挂载文件是一个 `JsonConfigurationSource`（`Optional = true`、`ReloadOnChange = true`），文件提供器以文件所在目录为根。文件变化时这个源重新读取，`IConfiguration` 的重载令牌触发，`IOptionsMonitor<T>` 重新绑定并调用 `OnChange` 回调。

### 热更新的边界

热更新只作用于读 `IConfiguration` 或 `IOptionsMonitor<T>` 的代码：

- 框架包的选项与资源绑定在装配时已经读完，改挂载文件里的 `XiHan:*` 键不会改变正在运行的特性，要滚动重启才生效。
- `IOptions<T>` 只绑定一次；要跟随变化就注入 `IOptionsMonitor<T>`，读 `CurrentValue` 或用 `OnChange` 注册回调。
- 运行中加进目录的文件要重启才装载；已有文件改内容才触发重载。
- 环境变量与命令行参数的优先级高于挂载文件，被它们覆盖的键改了文件也不会变。
- 容器里要开轮询式文件监视，见下一节。

Native AOT 下 `Configure<T>(IConfiguration)` 要打开配置绑定源生成器，重载照常，见[配置模型与选项](/configuration/options#native-aot-下的绑定)。

## 进阶与大型项目

### 容器与 Kubernetes 里的热更新

应用清单 `xihan.app.json` 的 `config.files` 列出要做成 ConfigMap 的文件（只写文件名，不带目录），`xihan pack` 据此生成 ConfigMap（`<name>-config`），只读挂到 `config.mountPath`，并在 Deployment 里设两个环境变量：

| 环境变量 | 值 | 作用 |
| --- | --- | --- |
| `XIHAN_CONFIG_PATH` | `mountPath`（缺省 `/etc/xihan`） | 宿主把这个目录里的 JSON 文件作为可重载配置源 |
| `DOTNET_USE_POLLING_FILE_WATCHER` | `1` | ConfigMap 以切换符号链接的方式更新，文件监视必须轮询 |

`config.files` 为空时不生成 ConfigMap，也不设这两个变量。ConfigMap 不加密、读得到它的人多，文件里有带值的凭据键（`Password`、`Secret`、`ApiKey`、`ConnectionStrings` 节这类）时 `pack` 以 `CLI_VALIDATION_007` 失败，凭据要放进绑定的 Secret 或环境变量。

::: warning ConfigMap 更新要用轮询监视
kubelet 更新 ConfigMap 卷时切换的是符号链接，默认的文件系统通知收不到变化，`IOptionsMonitor<T>` 永远不会更新。容器里要设 `DOTNET_USE_POLLING_FILE_WATCHER=1`。自己写 Deployment 而不用 `xihan pack` 时，别漏掉这一项。
:::

kubelet 同步 ConfigMap 有延迟，`kubectl edit configmap` 之后可能要一分钟左右端点才返回新值。以 `subPath` 方式挂载的 ConfigMap 收不到更新，这是 Kubernetes 的行为，见 [ConfigMap](https://kubernetes.io/zh-cn/docs/concepts/configuration/configmap/)。清单字段与产物的完整说明见[应用清单与 xihan pack](/deployment/pack)与 [Kubernetes](/deployment/kubernetes)。

### 组织多份文件

目录里可以有多份文件，按「`appsettings.json` 在前、其余按文件名序数」叠放：

- 公共配置写 `appsettings.json`，按主题拆出的文件（`features.json`、`limits.json`）随后覆盖它。要控制覆盖次序就用文件名控制，例如 `10-common.json`、`20-orders.json`。
- 文件名序数比较区分大小写，大写字母排在小写字母前面。
- 示例 `samples/KubernetesApp` 把 `appsettings.Production.json` 做成 ConfigMap，覆盖镜像里的 `Sample:Banner` 并把对象存储的根目录改到可写的 `/tmp` 下。

### 多环境

镜像只有一份，环境差异放在每个环境自己的 ConfigMap 与 Secret 里：开发与测试用较宽的开关，生产只放必须的覆盖项。环境名本身（`ASPNETCORE_ENVIRONMENT`）仍决定镜像里装载哪个 `appsettings.{环境}.json`，挂载目录叠在它上面。

## 扩展与二次开发

不用框架的宿主包、自己搭宿主时，可以照同样的规则装载挂载目录，`ConfigurationDirectory` 提供查找与识别两部分：

| 成员 | 说明 |
| --- | --- |
| `Variable` | 环境变量名 `XIHAN_CONFIG_PATH` |
| `BaseFileName` | 最先装载的文件名 `appsettings.json` |
| `Resolve(directory)` | 按装载顺序列出目录里的 JSON 文件的完整路径；`directory` 为空时读环境变量，目录不存在时为空列表 |
| `IsApplicationSettings(path, environmentName)` | 文件配置源的路径是不是宿主默认装载的 `appsettings.json` 或 `appsettings.{环境}.json` |

```csharp
using Microsoft.Extensions.Configuration.Json;
using XiHan.Framework.Kernel.Hosting;

public static class MountedConfiguration
{
    public static void AddMountedDirectory(IConfigurationBuilder configuration, string environmentName)
    {
        var sources = configuration.Sources;
        // 插在最后一个 appsettings 文件源之后，环境变量与命令行仍覆盖目录里的文件
        var index = sources.Count;
        for (var i = sources.Count - 1; i >= 0; i--)
        {
            if (sources[i] is FileConfigurationSource { Path: { } path } && ConfigurationDirectory.IsApplicationSettings(path, environmentName))
            {
                index = i + 1;
                break;
            }
        }

        foreach (var file in ConfigurationDirectory.Resolve())
        {
            var source = new JsonConfigurationSource { Path = file, Optional = true, ReloadOnChange = true };
            // 绝对路径要换成以所在目录为根的文件提供器
            source.ResolveFileProvider();
            sources.Insert(index++, source);
        }
    }
}
```

在调用内核的 `AddXiHan` 之前对 `builder.Configuration` 调用它即可。

## 常见问题

### 改了 ConfigMap，端点一直返回旧值

依次查：容器里有没有 `DOTNET_USE_POLLING_FILE_WATCHER=1`；ConfigMap 是不是以 `subPath` 挂载的；kubelet 是否已经同步（进 Pod 看文件内容）；这个键是否被环境变量覆盖了；读值的代码用的是不是 `IOptions<T>` 或在启动时缓存了值；改的是不是 `XiHan:*` 下的框架选项。

### Worker 服务里 XIHAN_CONFIG_PATH 没有生效

`Host.CreateApplicationBuilder` 加上内核的 `AddXiHan` 不装载配置目录，要么引用 `Hosting.CommandLine` 并用它的 `AddXiHan`（`using XiHan.Framework.Hosting.CommandLine;`），要么照[扩展与二次开发](#扩展与二次开发)自己装载。

### 目录里新加的文件没有被读到

文件列表在启动时确定，新文件要重启才装载。此外只读顶层的 `*.json`：子目录里的文件、扩展名不是 `.json` 的文件、以 `.` 开头的文件都不读。

### 挂载文件里能写环境相关的 appsettings 吗

能。目录里的 `appsettings.Production.json` 只是一个普通文件，按文件名序数排在目录里的 `appsettings.json` 之后，不看当前环境名；它整体叠在镜像里的 `appsettings.{环境}.json` 之上。

## 延伸阅读

- [配置模型与选项](/configuration/options)：选项的读取时机与配置键全集
- [资源绑定](/configuration/bindings)：凭据与连接信息不走 ConfigMap
- [应用清单与 xihan pack](/deployment/pack)：`config.files` 与 `config.mountPath`
- [Kubernetes](/deployment/kubernetes)：探针、停机宽限与配置热更新
- [Kernel](/packages/kernel)、[Hosting.AspNetCore](/packages/hosting-aspnetcore)、[Hosting.CommandLine](/packages/hosting-commandline)
- [ASP.NET Core 中的配置](https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/configuration/)、[Kubernetes ConfigMap](https://kubernetes.io/zh-cn/docs/concepts/configuration/configmap/)
