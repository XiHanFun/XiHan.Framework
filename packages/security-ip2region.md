来源：https://framework.docs.xihanfun.com/packages/security-ip2region

# XiHan.Framework.Security.Ip2Region

IP 归属地的 ip2region 离线库 Provider：按宿主提供的 IPv4 / IPv6 xdb 文件把 IP 地址解析为国家、省份、城市与运营商，不访问网络，提供 `security.ip-region@1`。适用于登录日志、风控条件（`environment.geo.*`）等需要归属地的场景。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Security.Ip2Region` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `security.ip-region@1`；依赖 `kernel.hosting@1` |
| 特性入口 | `Ip2RegionSecurityFeature`（清单 `xihan.security.ip2region`，`role: provider`） |
| 配置节 | `XiHan:Security:Ip2Region` |
| 依赖 | `XiHan.Framework.Security.Abstractions`、`IP2Region.Net`、`Microsoft.Extensions.Logging.Abstractions`；公开面不暴露第三方类型 |
| AOT | 兼容 |
| 稳定性 | Preview |

## 概念

`Ip2RegionSecurityFeature` 以单例 `Ip2RegionResolver` 实现 `IIpRegionResolver`。IPv4 与 IPv6 各一个 xdb 文件，首次用到某个地址族时整库读进内存，之后的查询都在内存里完成，单次查询约百纳秒，线程安全。数据来自 [ip2region](https://github.com/lionsoul2014/ip2region) 项目，框架包不带数据文件，xdb 由宿主提供（下载或生成方式见该项目）。

归属地是可选能力：不装本特性时容器里没有 `IIpRegionResolver`，调用方把归属地当作取不到，引用它的条件子句为无法判定。契约、调用来源与条件引擎的配合见 [IP 归属地](/security/ip-region)。

怎么选：需要离线、不出网、零配额的归属地时用本包；要换别的离线库或自己维护的地址段表，自己实现 `IIpRegionResolver` 并写一个提供 `security.ip-region@1` 的特性（见[扩展与二次开发](#扩展与二次开发)）。契约要求实现不访问网络，在线查询服务不适合放进这个接口。

## 快速开始

```bash
dotnet add package XiHan.Framework.Security.Ip2Region
```

把两个 xdb 文件放进项目的 `IpDatabases/` 并随应用发布：

```xml
<ItemGroup>
  <None Include="IpDatabases/*.xdb" CopyToOutputDirectory="PreserveNewest" />
</ItemGroup>
```

在 `AddXiHan` 里装配特性，`Program.cs` 的其余部分见[第一个应用](/getting-started/first-app)：

```csharp
using XiHan.Framework.Security.Ip2Region;

builder.AddXiHan(xihan => xihan.UseStandardProfile().UseFeature<Ip2RegionSecurityFeature>());
```

业务代码依赖契约而不是本包，没装 Provider 时照常工作：

```csharp
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Security.Abstractions.Network;

public sealed class LoginLocation(IServiceProvider services)
{
    // 没装归属地 Provider、回环或内网地址、查不到时都返回 null
    private readonly IIpRegionResolver? _resolver = services.GetService<IIpRegionResolver>();

    public string? Describe(string? remoteAddress)
        => _resolver is not null
            && IPAddress.TryParse(remoteAddress, out var address)
            && _resolver.Resolve(address).TryGetValue(out var region)
                ? region.Location
                : null;
}
```

远端地址从调用来源 `context.FindOrigin()` 的 `RemoteAddress` 取，带端点的完整示例见 [IP 归属地](/security/ip-region#快速开始)。

## 配置

| 键（`XiHan:Security:Ip2Region`） | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `V4Database` | `string` | `IpDatabases/ip2region_v4.xdb` | IPv4 的 xdb 文件；相对路径按 `AppContext.BaseDirectory` 解析 |
| `V6Database` | `string` | `IpDatabases/ip2region_v6.xdb` | IPv6 的 xdb 文件；相对路径同上 |

```json
{
  "XiHan": {
    "Security": {
      "Ip2Region": {
        "V4Database": "/data/ip2region/ip2region_v4.xdb",
        "V6Database": "/data/ip2region/ip2region_v6.xdb"
      }
    }
  }
}
```

路径不能为空白（装配时抛出 `ArgumentException`）；文件在首次解析该地址族时才加载，路径错了不会让启动失败，只会让该族一律无值并记警告。

## 详细用法

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `Ip2RegionSecurityFeature` | 特性入口 |
| `Ip2RegionOptions` | `V4Database`、`V6Database`；`FromConfiguration` 读取上表 |
| `Ip2RegionResolver` | `IIpRegionResolver` 的实现，`IDisposable`，释放已加载的查询器 |

结果类型 `IpRegion`（`Country`、`Province`、`City`、`Isp`、`CountryCode`，展示文本 `Location`）在 [Security.Abstractions](/packages/security-abstractions) 的 `Network` 命名空间。

### 两种记录格式

xdb 里每个地址段对应一条以 `|` 分隔的记录文本。ip2region 的数据文件有两种记录格式，解析器按第五段自动识别：

> 图：ip2region 数据文件有两种记录格式：第五段是两位大写字母的按带国家代码的格式拆，否则按带区域段的格式拆；0 与空段视为未知

所以 `CountryCode` 只在带国家代码的数据文件里有值；按国家判定的风控规则要用这种数据文件，或改用 `Country`。

## 行为与限制

- IPv4 映射的 IPv6 地址按 IPv4 查。
- 不查的地址：回环；IPv4 的 10/8、172.16/12、192.168/16；IPv6 的链路本地、站点本地与组播。它们直接返回无值，不访问库。其他地址（如 IPv4 的 `100.64.0.0/10`、IPv6 的 `fc00::/7`）照常查库，查不到就是无值。
- 某个地址族的文件不存在或加载失败时记一条 Warning（日志类别 `XiHan.Framework.Security.Ip2Region.Ip2RegionResolver`），之后该族一律无值、不会重试加载，应用照常运行；换好文件后要重启。
- 记录解析：每段去掉首尾空白，`0` 与空段为未知；第一段是 `Reserved`（保留地址）或国家、省份、城市、运营商全部未知时返回无值。
- 单次查询失败（库损坏、地址超出库的范围）按无值处理，只记 Debug 日志，地址不进日志；`Resolve` 不抛出。
- `Ip2RegionResolver` 是单例，应用停止时释放已加载的查询器；加载只发生一次，并发的首次查询等待同一次加载。

## 进阶与大型项目

- **数据更新**：替换 xdb 后重启（多实例滚动重启）。可以把数据文件放在镜像之外的挂载目录，配绝对路径，更新数据不用重新构建镜像。
- **内存**：每个进程各持有一份完整的库，进程多的部署要把它算进容量规划；只用 IPv4 时不放 IPv6 文件，代价是 IPv6 地址一律无值并记一条警告。
- **冷启动**：首次查询某个地址族时要读整个文件，这次查询会慢一些；对延迟敏感时可以在启动后用一个公网地址先查一次预热。
- **隐私**：日志里存归属地而不是完整 IP，或给 IP 设更短的保留期。

## 扩展与二次开发

换数据源时实现 `IIpRegionResolver`，写一个提供 `security.ip-region@1` 的特性，并与本包二选一装配。实现要遵守契约：线程安全、不访问网络、IPv4 映射地址按 IPv4 查、回环与私有网段与查不到都返回无值、不抛出。完整示例见 [IP 归属地](/security/ip-region#扩展与二次开发)。

## 常见问题

### 所有地址都是无值

先看是不是回环或内网地址（本机调试总是如此）；再看日志里 `Ip2RegionResolver` 的 Warning，核对文件路径与输出目录里是否真有 xdb 文件。

### `CountryCode` 总是 `null`

数据文件是带区域段的那种记录格式，没有国家代码。换带国家代码的数据文件。

### 更新了 xdb 文件，结果没变

库在首次使用时整库读进内存，运行中替换文件不会生效，重启应用。

## 延伸阅读

- 指南：[IP 归属地](/security/ip-region)、[RBAC 授予与条件](/security/grants)
- 包参考：[Security.Abstractions](/packages/security-abstractions)
- 规范：RFC-0008《认证与授权》「IP 归属地」
- 外部：[ip2region 项目](https://github.com/lionsoul2014/ip2region)
