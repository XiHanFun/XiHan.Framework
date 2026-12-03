来源：https://framework.docs.xihanfun.com/security/ip-region

# IP 归属地

这一页讲怎样把调用方的 IP 地址解析成国家、省份、城市与运营商：契约 `IIpRegionResolver` 与结果 `IpRegion`，离线库 Provider `Security.Ip2Region` 的装配与数据文件，怎样在操作里拿到调用来源的远端地址去解析，以及它与条件引擎的配合。读完你能在登录日志里记下归属地，并在风控条件里按国家判定。阅读前先读 [RBAC 授予与条件](/security/grants)与[调用上下文](/startup/invocation-context)。

## 概念

登录日志要显示「来自广东深圳 电信」，风控规则要写「境外登录需要二次验证」，异常检测要比较两次登录的归属地。这些都要把 IP 变成地理信息。在线查询服务会把用户 IP 发到第三方，还带来延迟与配额；直接依赖某个库又会让应用和它绑死。框架把归属地做成可选能力 `security.ip-region@1`：

| 类型 | 说明 |
| --- | --- |
| `IIpRegionResolver` | 唯一的方法 `Resolve(IPAddress)` 返回 `Maybe<IpRegion>`；查不到、不该查、没有数据都返回无值，不抛出。实现须线程安全、不访问网络 |
| `IpRegion` | 结果记录：`Country`、`Province`、`City`、`Isp`、`CountryCode`（两位国家代码），各段都可能缺失 |
| `IpRegion.Location` | 展示文本：国家、省份、城市、运营商去掉缺失与重复（不区分大小写）后以空格连接，如 `中国 广东省 深圳市 电信` |

参考实现 `Security.Ip2Region` 用 [ip2region](https://github.com/lionsoul2014/ip2region) 离线库在内存里查询，不出网。宿主可以不装：容器里没有 `IIpRegionResolver` 时，调用方把归属地当作取不到，引用归属地的条件子句为无法判定，`IsNull` / `IsNotNull` 照常判定。

> 图：Ip2RegionResolver.Resolve 的判定顺序：任何一步取不到都返回无值而不抛出，调用方只需处理有值与无值两种情况

几条约定贯穿全页：

- IPv4 映射的 IPv6 地址（`::ffff:a.b.c.d`）按 IPv4 查。
- 回环与私有网段直接返回无值，不查库，所以本机调试总是取不到。
- 数据文件缺失、加载失败或单次查询出错都只是无值并记日志，应用照常运行。

## 快速开始

```bash
dotnet add package XiHan.Framework.Security.Ip2Region
```

框架包不带数据文件，IPv4 与 IPv6 各一个 xdb 文件由宿主提供（取得方式见 [Security.Ip2Region](/packages/security-ip2region)），随应用发布，例如在项目文件里复制到输出目录：

```xml
<ItemGroup>
  <None Include="IpDatabases/*.xdb" CopyToOutputDirectory="PreserveNewest" />
</ItemGroup>
```

接在[第一个应用](/getting-started/first-app)换成 Standard 组合后的 `Program.cs` 上，`AddXiHan` 多一个特性，`app.UseXiHan()` 之后多一个端点：

```csharp
using System.Net;
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Security.Abstractions.Network;
using XiHan.Framework.Security.Ip2Region;

builder.AddXiHan(xihan => xihan.UseStandardProfile().UseFeature<Ip2RegionSecurityFeature>());

// 调用来源的远端地址由 UseXiHan() 写进调用上下文；回环与内网地址解析为无值
app.MapGet("/where", (HttpContext http, IIpRegionResolver regions) =>
{
    var origin = http.FindXiHanContext().ValueOrThrow().FindOrigin();
    return origin.TryGetValue(out var o)
        && IPAddress.TryParse(o.RemoteAddress, out var address)
        && regions.Resolve(address).TryGetValue(out var region)
            ? region.Location
            : "unknown";
});
```

本机访问 `/where` 响应 `unknown`，因为回环地址不查；经反向代理部署并在 `UseXiHan()` 之前 `UseForwardedHeaders()` 后，远端地址是真实客户端地址，响应形如 `中国 广东省 深圳市 电信`。

## 详细用法

### 配置

上例没写配置，用的是缺省路径。配置节 `XiHan:Security:Ip2Region`：

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `V4Database` | `string` | `IpDatabases/ip2region_v4.xdb` | IPv4 库文件；相对路径按 `AppContext.BaseDirectory` 解析 |
| `V6Database` | `string` | `IpDatabases/ip2region_v6.xdb` | IPv6 库文件；规则同上 |

值写成空白在启动时抛出 `ArgumentException`。文件在首次解析该地址族时才加载，路径写错不会让启动失败，只会让该族一律无值并记一条警告（日志类别 `XiHan.Framework.Security.Ip2Region.Ip2RegionResolver`）。所以启动没报错而所有地址都是无值时，先看日志里的这条警告，再核对路径与项目文件里的 `CopyToOutputDirectory`。只用 IPv4 的部署可以不放 IPv6 文件，代价是 IPv6 地址一律无值、首次遇到时记一条警告。

### 在操作里用调用来源解析

调用来源 `InvocationOrigin` 由宿主在构造调用上下文时写入，`context.FindOrigin()` 读它。依赖契约而不是 Provider，没装时照常工作：

```csharp
using System.Net;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions.Network;

public sealed class CallerLocation(IIpRegionResolver? regions = null)
{
    // 没装归属地 Provider、没有调用来源、回环或内网地址、查不到时都返回 null
    public string? Describe(InvocationContext context)
    {
        if (regions is null || !context.FindOrigin().TryGetValue(out var origin))
        {
            return null;
        }

        return IPAddress.TryParse(origin.RemoteAddress, out var address) && regions.Resolve(address).TryGetValue(out var region)
            ? region.Location
            : null;
    }
}
```

构造函数参数 `IIpRegionResolver? regions = null` 让容器里没有该服务时也能解析出 `CallerLocation`。在操作处理器里把它写进登录记录：

```csharp
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;

[Operation(Id, Expose = Expose.Http, Permission = "sessions.record")]
public sealed class RecordLogin(CallerLocation location, ILoginLog log) : IOperation<RecordLoginRequest, RecordLoginResponse>
{
    public const string Id = "sessions.record-login";

    public async ValueTask<Result<RecordLoginResponse>> HandleAsync(RecordLoginRequest request, InvocationContext context)
    {
        // 归属地是展示信息，取不到就记空，不让登录失败
        await log.AppendAsync(context.GetSecurity().Principal, location.Describe(context), context.CancellationToken);
        return new RecordLoginResponse();
    }
}
```

`ILoginLog`、`RecordLoginRequest`、`RecordLoginResponse` 是应用自己的类型（`ILoginLog.AppendAsync(Principal, string?, CancellationToken)`）。

### 远端地址从哪来

`RemoteAddress` 是宿主写进调用来源的文本地址，没有网络对端时为 `null`：

| 调用从哪进来 | `RemoteAddress` |
| --- | --- |
| HTTP 端点（`UseXiHan()`） | 连接的对端地址；在 `UseXiHan()` 之前 `UseForwardedHeaders()` 时是转发头改写后的客户端地址；IPv4 映射的 IPv6 还原为 IPv4 |
| gRPC | 同 HTTP，经同一个宿主构造上下文 |
| MCP 的 HTTP 传输 | 沿用外层 HTTP 请求的远端地址 |
| MCP 的 stdio 传输、命令行、进程内调用 | `null` |

不要自己从请求头读 `X-Forwarded-For`：未经可信代理过滤的值可以被客户端伪造，见 [ASP.NET Core 宿主](/web/hosting)与 [ASP.NET Core 的代理与负载均衡配置](https://learn.microsoft.com/aspnet/core/host-and-deploy/proxy-load-balancer)。

### 与条件引擎配合

条件引擎（见 [RBAC 授予与条件](/security/grants#条件引擎)）的属性由应用的 `IConditionAttributeSource` 提供。归属地属性的约定名是 `environment.geo.*`；取不到时返回 `ConditionAttributeValue.Missing`，子句为无法判定、按不命中计，所以「境外登录」这类规则在没装 Provider 时不会误伤：

```csharp
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Security.Abstractions.Network;

public static class GeoAttributes
{
    // 给条件属性来源用：没装归属地 Provider 或查不到时返回 null，属性按取不到处理
    public static string? CountryCode(IServiceProvider services, IPAddress address)
        => services.GetService<IIpRegionResolver>() is { } resolver && resolver.Resolve(address).TryGetValue(out var region)
            ? region.CountryCode
            : null;
}
```

把 `environment.geo.countryCode` 登记为 `ConditionValueKind.String` 属性后，条件 `environment.geo.countryCode NotEquals CN` 表示境外来源；来源取不到时子句无法判定，由规则的其他组决定结果。授权策略拿不到调用上下文，依赖调用来源的条件放在 Authorize 阶段之前的管道中间件里求值。

规则里用 `CountryCode`，不要用 `Country` 的中文名：名称随数据文件变化，两位代码稳定。注意只有一种记录格式带国家代码，另一种格式下 `CountryCode` 为 `null`，见 [Security.Ip2Region](/packages/security-ip2region#行为与限制)。

## 进阶与大型项目

- **数据更新**：替换 xdb 文件后重启应用。库在首次使用时整库读进内存，运行中替换文件不会生效；多实例部署按滚动发布逐台替换，期间不同实例的结果可能短暂不一致。
- **内存**：每个进程各持有一份完整的库，进程多的部署（每台多个工作进程、多个应用共用一台机器）要把这部分内存算进容量规划。只用到 IPv4 时不放 IPv6 文件就不会加载。
- **隐私**：登录日志存归属地文本而不是完整 IP，或两者分开存、IP 设更短的保留期；单次查询失败的日志不带地址。
- **代理链**：反向代理后面的部署只信任已知代理（`ForwardedHeadersOptions.KnownProxies` / `KnownNetworks`），否则 `RemoteAddress` 是代理的地址，所有用户的归属地都一样。
- **风控只作参考**：归属地来自公开数据，代理、VPN 与移动网络都会让它失真。把它当作提高验证强度的信号（比如要求二次验证），不要当作唯一的拒绝依据。

## 扩展与二次开发

换成别的离线库或自己维护的地址段表时，实现 `IIpRegionResolver` 并写一个提供 `security.ip-region@1` 的特性；它与 `Security.Ip2Region` 不同时装配。实现要遵守契约：线程安全、不访问网络、IPv4 映射地址按 IPv4 查、回环与私有网段与查不到都返回无值、不抛出。

```csharp
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;
using XiHan.Framework.Security.Abstractions;
using XiHan.Framework.Security.Abstractions.Network;

// 自己的归属地实现：别的离线库或自己维护的地址段表；不访问网络、查不到返回无值、不抛出
public sealed class StaticIpRegionResolver : IIpRegionResolver
{
    private static readonly IPNetwork _office = IPNetwork.Parse("203.0.113.0/24");

    public Maybe<IpRegion> Resolve(IPAddress address)
        => _office.Contains(address) ? new IpRegion("中国", "广东省", "深圳市", null, "CN") : default(Maybe<IpRegion>);
}

// 提供 security.ip-region@1，与 Security.Ip2Region 不同时装配
public sealed class StaticIpRegionFeature : IFeature
{
    public Manifest Manifest { get; } = new()
    {
        Id = "shop.ip-region",
        Package = "Shop",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Experimental,
        Kind = ManifestKind.Provider,
        Role = ManifestRole.Provider,
        Provides = [new CapabilityDeclaration(SecurityCapabilities.IpRegion, SecurityCapabilities.Version)],
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Entry = typeof(StaticIpRegionFeature).FullName,
    };

    public void Configure(FeatureContext context)
        => context.Services.AddSingleton<IIpRegionResolver, StaticIpRegionResolver>();
}
```

需要在线查询服务的场景（更精细的城市、实时的代理识别）不要放进 `IIpRegionResolver`：它在请求路径上被同步调用，契约要求不访问网络。把在线查询做成应用自己的异步服务，在登录之后的后台任务里补全。

## 常见问题

### 本机调试为什么总是 `unknown`

回环与私网地址不查，直接返回无值。调试时给 `Resolve` 传一个公网地址（如 `IPAddress.Parse("...")`），或在测试里用 `DictionaryConditionAttributeSource` 直接给属性值。

### 部署在反向代理后面，拿到的 IP 是代理的

`RemoteAddress` 取连接的对端地址。在 `UseXiHan()` 之前调用 `UseForwardedHeaders()` 并配置可信代理，远端地址就是转发头里的客户端地址。

### 所有地址都是无值，启动也没报错

文件在首次查询时才加载，路径错了只记警告。看日志类别 `XiHan.Framework.Security.Ip2Region.Ip2RegionResolver` 的警告，核对 `V4Database` / `V6Database` 与输出目录里的文件。

### `CountryCode` 总是 `null`

数据文件是不带国家代码的那种记录格式。换带国家代码的数据文件，或在规则里改用 `Country`。

### gRPC 和 MCP 调用也有远端地址吗

gRPC 与 MCP 的 HTTP 传输有，经同一个 ASP.NET Core 宿主构造上下文；MCP 的 stdio 传输、命令行与进程内调用没有网络对端，`RemoteAddress` 为 `null`。

## 延伸阅读

- 包参考：[Security.Ip2Region](/packages/security-ip2region)、[Security.Abstractions](/packages/security-abstractions)
- 相关章节：[调用上下文](/startup/invocation-context)、[RBAC 授予与条件](/security/grants)、[审计](/common/auditing)、[ASP.NET Core 宿主](/web/hosting)
- 规范：RFC-0008《认证与授权》「IP 归属地」
- 外部：[ip2region 项目](https://github.com/lionsoul2014/ip2region)、[ASP.NET Core 的代理与负载均衡配置](https://learn.microsoft.com/aspnet/core/host-and-deploy/proxy-load-balancer)
- 下一步：[出站地址策略](/security/outbound)
