来源：https://framework.docs.xihanfun.com/security/outbound

# 出站地址策略

这一页讲框架怎样防服务端请求伪造（SSRF）：向用户给的地址发请求时，缺省只能连公网地址，回环、私网、链路本地与云元数据地址都要在配置里放行。读完你能知道哪些框架路径已经接入了策略、本地开发怎样放行、怎样把同一个策略接到自己的 `HttpClient` 与非 HTTP 连接上。阅读前先读[配置模型与选项](/configuration/options)。

## 概念

流程定义里的 `Http` 节点、租户填的存储端点、Webhook 回调地址，都是别人给服务器的地址。不加限制时，租户管理员能让服务器去访问内网服务，或者取云元数据地址 `169.254.169.254` 上的临时凭据。这类攻击叫服务端请求伪造，一般介绍见[维基百科的 Server-side request forgery](https://en.wikipedia.org/wiki/Server-side_request_forgery)。

只查 URL 挡不住：公网域名可以解析到内网地址，解析结果也可以在检查之后变掉（DNS 重绑定），对方还可以用 3xx 把请求引过去。所以框架把检查放在建立连接的那一刻，按解析出的实际 IP 判断，连接用的就是检查过的地址：

| 部件 | 说明 |
| --- | --- |
| `OutboundAddressPolicy` | 内核里的策略，宿主总是登记为单例（`Kernel.Security` 命名空间） |
| `OutboundAddressOptions` | 放行项，读配置节 `XiHan:Security:Outbound`，装配时读一次 |
| `OutboundAddressDeniedException` | 地址全部被拒绝时的异常，只带请求里的 `Host` 与 `Port` |

> 图：检查放在建立连接的那一刻：解析一次、按实际 IP 过滤、连的就是检查过的地址，重定向的目标同样经过连接回调

## 快速开始

本地开发时在 `appsettings.Development.json` 放行回环地址，不要写进会带到生产环境的配置：

```json
{
  "XiHan": {
    "Security": {
      "Outbound": {
        "AllowLoopback": true
      }
    }
  }
}
```

也可以用环境变量 `XiHan__Security__Outbound__AllowLoopback=true`。

应用向用户给的地址发请求时，用同一个策略，`Apply` 把它接到 `SocketsHttpHandler` 上。接在[第一个应用](/getting-started/first-app)的 `Program.cs` 上，`builder.Build()` 之前多登记一个命名客户端：

```csharp
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Security;

// 命名客户端：地址来自用户配置的 Webhook，连接时按解析出的 IP 判断
builder.Services.AddHttpClient("bot-webhook")
    .UseSocketsHttpHandler(static (handler, services) => services.GetRequiredService<OutboundAddressPolicy>().Apply(handler));
```

被拒绝时 `HttpClient` 抛 `HttpRequestException`，`InnerException` 是 `OutboundAddressDeniedException`：

```csharp
using System.Net.Http;
using XiHan.Framework.Kernel.Security;

public sealed class WebhookSender(IHttpClientFactory clients)
{
    public async Task<bool> SendAsync(Uri url, HttpContent content, CancellationToken cancellationToken)
    {
        var client = clients.CreateClient("bot-webhook");
        try
        {
            using var response = await client.PostAsync(url, content, cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException exception) when (exception.InnerException is OutboundAddressDeniedException denied)
        {
            // 告诉用户 denied.Host 不允许，不要把解析出的地址写给他
            return false;
        }
    }
}
```

开发环境里向 `http://localhost:8080/hook` 发请求成功；生产环境没有放行回环，同一请求抛出带 `OutboundAddressDeniedException` 的异常，日志类别 `XiHan.Framework.Kernel.Security.OutboundAddressPolicy` 有一条 Warning，带主机、端口和解析出的地址。向 `http://169.254.169.254/` 的请求在任何环境都被拒绝。

## 详细用法

### 缺省行为

| 地址 | 缺省 | 怎么放行 |
| --- | --- | --- |
| 公网 IPv4、全球单播 IPv6 | 允许 | 不需要 |
| 回环 `127.0.0.0/8`、`::1` | 拒绝 | `AllowLoopback` |
| 私网 `10.0.0.0/8`、`172.16.0.0/12`、`192.168.0.0/16`、`fc00::/7` | 拒绝 | `AllowPrivateNetwork` |
| 云的 IPv6 元数据：AWS `fd00:ec2::254`、GCP `fd20:ce::254`、Oracle `fd00:c1::a9fe:a9fe` | 拒绝，开了私网也拒绝 | 只能写进 `AllowedNetworks` |
| 链路本地 `169.254.0.0/16`（多数云的 IPv4 元数据地址在这里） | 拒绝 | 只能写进 `AllowedNetworks` |
| 运营商级 NAT `100.64.0.0/10`（阿里云元数据 `100.100.100.200` 在这里） | 拒绝 | 只能写进 `AllowedNetworks` |
| `0.0.0.0/8`、`192.0.0.0/24`、`192.88.99.0/24`、`198.18.0.0/15`、文档地址、组播、保留段 | 拒绝 | 只能写进 `AllowedNetworks` |
| 全球单播 `2000::/3` 之外的 IPv6（含 `fe80::/10`），以及其中的 `2001::/23`、`2001:db8::/32`、`3fff::/20` | 拒绝 | 只能写进 `AllowedNetworks` |

`::ffff:127.0.0.1`、`64:ff9b::7f00:1`、`2002:7f00:1::` 这些把 IPv4 写进 IPv6 的形式，按里面的 IPv4 判断。`http://2130706433/`、`http://0x7f.0.0.1/` 这些写法解析出来还是 `127.0.0.1`，同样被拒绝。一个 IP 的完整判定顺序（`IsAllowed`）：

> 图：IsAllowed 的判定顺序：放行网段优先于一切拒绝规则，云元数据地址开了私网也拒绝，内嵌的 IPv4 按 IPv4 重判

### 配置

配置节 `XiHan:Security:Outbound`，装配时读一次，改了要重启应用；值不合法时启动失败：

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `AllowLoopback` | `bool` | `false` | 放行回环地址。本地开发用，生产环境不要打开：回环地址上通常是不设防的管理端口 |
| `AllowPrivateNetwork` | `bool` | `false` | 放行私网地址。不含链路本地、运营商级 NAT 与云元数据地址 |
| `AllowedNetworks` | `string[]` | 空 | 放行的网段，CIDR 写法，主机位必须为零（`10.1.0.0/16`，不能写 `10.1.2.3/16`）；单个地址写成 `/32` 或 `/128`。优先于全部拒绝规则 |
| `AllowedHosts` | `string[]` | 空 | 放行的主机名，不区分大小写，整名相等，不支持通配符；不带协议和端口，国际化域名写 ASCII 形式 |

只需要内网里的几个服务时，优先用 `AllowedHosts` 或 `AllowedNetworks` 收窄范围，不要整个打开 `AllowPrivateNetwork`。`AllowedHosts` 只看请求里写的主机名，不看它解析到哪里，所以这个名字的 DNS 要是可信的。

放行项也可以在代码里给：内核在 `AddXiHan` 里用 `TryAddSingleton` 登记选项，容器里已有 `OutboundAddressOptions` 时就用它、不读配置。适合放行项来自应用自己的配置中心或部署清单的场景：

```csharp
using System.Net;
using XiHan.Framework.Kernel.Security;

// 先于内核登记自己的放行项：内核只在容器里没有时才从配置读
builder.Services.AddSingleton(new OutboundAddressOptions
{
    AllowedHosts = ["minio"],
    AllowedNetworks = [IPNetwork.Parse("10.20.0.0/16")],
});
```

代码里给的网段不经过配置读取时的主机位检查，写成 `10.20.0.0/16` 这样的规范形式。

### 本地开发放行

`AllowLoopback` 只放行回环地址。本地的容器服务通常在别的地址上，按服务名放行：

```json
{
  "XiHan": {
    "Security": {
      "Outbound": {
        "AllowLoopback": true,
        "AllowedHosts": ["minio", "host.docker.internal"]
      }
    }
  }
}
```

开着代理软件的 fake-ip 模式（TUN 模式下常见）时，公网域名解析出来是 `198.18.0.0/15` 里的地址，缺省全部被拒绝，表现是连公网也报地址不允许，日志里解析出的地址都在这一段。开发机上这样放行：

```json
{
  "XiHan": {
    "Security": {
      "Outbound": {
        "AllowedNetworks": ["198.18.0.0/15"]
      }
    }
  }
}
```

这段放行之后，策略只能看到假地址，真实目标由代理决定，所以只用在开发机上。

### 接到自己的 HttpClient

命名客户端的写法见「快速开始」。手工建的客户端：

```csharp
using System.Net.Http;
using XiHan.Framework.Kernel.Security;

public static class GuardedHttp
{
    public static HttpClient Create(OutboundAddressPolicy addresses)
    {
        var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) };
        addresses.Apply(handler);
        return new HttpClient(handler);
    }
}
```

`Apply` 设置处理器的 [`ConnectCallback`](https://learn.microsoft.com/dotnet/api/system.net.http.socketshttphandler.connectcallback)，每条新连接都走它，重定向的目标也一样；同时关掉 `UseProxy`。同一策略重复 `Apply` 没有副作用。

OpenAI Provider 的端点来自用户时（让租户填自己的模型网关），给它的命名客户端接上：

```csharp
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.AI.OpenAI;
using XiHan.Framework.Kernel.Security;

builder.Services.AddHttpClient(OpenAIFeature.HttpClientName)
    .UseSocketsHttpHandler(static (handler, services) => services.GetRequiredService<OutboundAddressPolicy>().Apply(handler));
```

### 不是 HTTP 的连接

地址同样来自用户、但不走 HTTP 时（租户自己填的 SMTP 服务器），用 `ConnectAsync`。规则与 HTTP 路径相同（HTTP 的连接回调就是调用它），连的就是检查过的地址：

```csharp
using System.Net.Sockets;
using XiHan.Framework.Kernel.Security;

public sealed class TenantSmtp(OutboundAddressPolicy addresses)
{
    public async Task<Socket> ConnectAsync(string host, int port, CancellationToken cancellationToken)
    {
        // 连好的套接字由调用方释放；协议库接过去之后自己做 STARTTLS
        return await addresses.ConnectAsync(host, port, cancellationToken);
    }
}
```

| 情况 | 结果 |
| --- | --- |
| 主机名空白、端口不在 1～65535 | `ArgumentException` |
| 主机名解析不到地址 | `SocketException`（`HostNotFound`） |
| 解析出的地址全部被拒绝 | Warning 日志，抛 `OutboundAddressDeniedException`，不发起连接 |
| 一部分被拒绝 | Debug 日志，只连其余的 |
| 允许的地址都连不上 | 按顺序逐个试，最后一个 `SocketException` 原样抛出 |

自己连接的驱动（数据库、消息代理等）不经过这里。

### 保存配置时提前提示

要在用户保存端点时就提示，用 `IsAllowed(IPAddress)` 判断解析出的地址。它只是提前给出提示，连接时还会再查，不能代替连接时的检查：

```csharp
using System.Net;
using XiHan.Framework.Kernel.Security;

public sealed class EndpointHint(OutboundAddressPolicy addresses)
{
    // 保存配置时的提前提示；连接时还会再查一次
    public async Task<bool> LooksAllowedAsync(string host, CancellationToken cancellationToken)
    {
        var resolved = await Dns.GetHostAddressesAsync(host, cancellationToken);
        return resolved.Any(addresses.IsAllowed);
    }
}
```

`IsAllowed` 不看 `AllowedHosts`（它只认地址）。不要先解析、再用 `IsAllowed` 判断、再自己连接：两次解析之间就是 DNS 重绑定的窗口，连接一律走 `Apply` 或 `ConnectAsync`。

### 框架的哪些路径过策略

是否接入取决于地址是不是用户给的：

| 路径 | 地址来源 | 是否接入 |
| --- | --- | --- |
| 工作流 `Http` 活动的缺省客户端 | 流程定义，租户管理员可编辑 | 接入 |
| CloudEvents Webhook | 运维配置，但接收方是第三方，它的 3xx 能把请求引到内网 | 接入 |
| S3 命名实例 | 定义可能来自应用的库，端点可能是租户填的 | 接入 |
| S3 缺省实例 | 运维配置 | 不接入 |
| OpenAI Provider | 运维配置，本地模型多在回环或内网 | 不接入；端点来自用户时按上文接上 |
| OpenID Connect 发现与 JWKS | 运维配置，签发者本身就是令牌的信任根 | 不接入；`OpenIdConnectMetadataCache` 接受应用传入的 `HttpClient` |
| Nacos、Kubernetes API Server、OTLP 导出 | 运维配置，都在内网 | 不接入 |
| 进程外插件通道、CLI 健康探测 | 本机，由框架自己决定 | 不接入 |
| 数据库、缓存、消息代理 | 驱动自己连接 | 策略管不到 |

S3 命名实例在设置里配了代理时，过策略的是代理的地址，端点由代理去连；策略放行了一个内网代理，填设置的人就能经它到达策略本来拒绝的地址。所以命名实例配代理要运营方打开 `XiHan:ObjectStorage:S3:NamedInstancesAllowProxy`（缺省 `false`，实例自己的设置打不开它），见[分片、预签名与命名实例](/object-storage/advanced)。

地址被拒绝时：

| 路径 | 结果 |
| --- | --- |
| `Http` 活动 | 节点故障 `WORKFLOW_UNEXPECTED_001`，消息键 `workflow.http.address_denied`，参数 `host` |
| CloudEvents Webhook | `PROTOCOLS_UNAVAILABLE_002`，`reason` 是 `OutboundAddressDeniedException` 的类型全名 |
| S3 命名实例 | 与连不上同样处理：建实例时的探测只算尚未确认，读写返回 `OBJECTSTORAGE_UNAVAILABLE_001` |

错误里只有请求里写的主机名，没有解析出的地址，这是内网信息。排查看日志类别 `XiHan.Framework.Kernel.Security.OutboundAddressPolicy` 的 Warning，带主机、端口和解析出的地址。

### 限制

- **代理**：`Apply` 会关掉 `UseProxy`。经代理时连接回调看到的是代理的地址，查不到真正的目标。之后再打开代理就绕过了策略，要用代理就在代理上做这层限制。
- **已有连接回调**：处理器已经有别的 `ConnectCallback` 时，`Apply` 抛 `InvalidOperationException`，两者只能有一个。
- **替换主处理器**：`ConfigurePrimaryHttpMessageHandler` 或替换工作流的 `WorkflowHttpClient` 之后，由替换后的处理器决定能连哪里，测试替身就是这样接入的。
- **HTTP/3**：走 QUIC，不经过连接回调。请求缺省是 HTTP/1.1，把 `Version` 设成 3.0 的请求不受保护。

## 进阶与大型项目

- **生产配置最小化**：生产环境不开 `AllowLoopback`，尽量不开 `AllowPrivateNetwork`；自建对象存储、内部网关这类目标逐个写进 `AllowedHosts`，或写精确到服务网段的 `AllowedNetworks`。
- **按环境分文件**：放行项写在 `appsettings.{Environment}.json` 或部署平台的环境变量里，不进共享的 `appsettings.json`，避免开发机的放行带到生产。
- **出口网关**：所有出站都经过统一的出口代理时，代理上的访问控制才是最后一道线：`Apply` 关掉了处理器的代理，经代理的客户端不受本策略保护，要在代理上配同样的拒绝规则。
- **监控**：对 `OutboundAddressPolicy` 的 Warning 设告警。偶发的是用户填错，成批出现可能是有人在探测内网。
- **把拒绝原因翻译给用户**：对外只说「该地址不允许」并带主机名，不要回显解析出的 IP 或内网拓扑。

## 扩展与二次开发

- 策略本身不可替换：它是内核单例，规则来自规范，框架的接入路径都依赖它。能调整的是放行项（配置或代码登记的 `OutboundAddressOptions`）。
- 应用自己的出站路径按地址来源决定是否接入：地址来自用户（租户、终端用户、可编辑的定义）就接入，HTTP 用 `Apply`，其他协议用 `ConnectAsync`。
- 需要更细的规则（按租户放行不同网段、按目标端口限制）时，在应用层先做业务校验，再把连接交给策略；不要在策略前面加自己的 `ConnectCallback`，两者只能有一个。

## 常见问题

### 连公网域名也报地址不允许

看日志里 `OutboundAddressPolicy` 的 Warning 带的解析地址。落在 `198.18.0.0/15` 是代理软件的 fake-ip 模式，按「本地开发放行」在开发机上放行这段；落在私网段说明这个域名在内网 DNS 里解析成了内网地址，按需要用 `AllowedHosts` 放行这个名字，或用 `AllowedNetworks` 放行精确的网段。

### 本地连 MinIO、Docker 里的服务被拒绝

容器服务的地址在私网段，`AllowLoopback` 管不到。在开发配置里把服务名写进 `AllowedHosts`。

### 打开了 `AllowPrivateNetwork`，云元数据还是连不上

有意为之：云的元数据地址开了私网也拒绝，确实要连时只能把精确地址写进 `AllowedNetworks`（如 `169.254.169.254/32`）。一般应用不需要。

### 自己的 `HttpClient` 已经有 `ConnectCallback`，`Apply` 报错

两者只能有一个：在自己的回调里调用 `OutboundAddressPolicy.ConnectAsync(host, port, ct)` 拿到套接字，再包成 `NetworkStream` 返回，就把策略并进了自己的回调。

## 延伸阅读

- 包参考：[Kernel](/packages/kernel)、[Protocols.CloudEvents](/packages/protocols-cloudevents)、[ObjectStorage.S3](/packages/objectstorage-s3)、[Workflow.Abstractions](/packages/workflow-abstractions)
- 相关章节：[配置模型与选项](/configuration/options)、[活动与扩展](/workflow/activities)、[分片、预签名与命名实例](/object-storage/advanced)、[CloudEvents](/protocols/cloudevents)
- 规范：RFC-0008《认证与授权》「出站地址策略」
- 外部：[Server-side request forgery（维基百科）](https://en.wikipedia.org/wiki/Server-side_request_forgery)、[SocketsHttpHandler.ConnectCallback](https://learn.microsoft.com/dotnet/api/system.net.http.socketshttphandler.connectcallback)、[RFC 1918 私网地址](https://www.rfc-editor.org/rfc/rfc1918)
- 下一步：[缓存读写](/caching/basics)
