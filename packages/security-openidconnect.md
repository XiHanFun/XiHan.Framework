来源：https://framework.docs.xihanfun.com/packages/security-openidconnect

# XiHan.Framework.Security.OpenIdConnect

认证的 OpenID Connect Provider：从签发者的发现文档与 JWKS 取签名密钥，校验 `Bearer` 令牌（非对称签名、签发者、受众、有效期），签发者轮换密钥时按需刷新，提供 `security.authentication@1`。适用于令牌由外部身份提供方签发的应用。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Security.OpenIdConnect` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `security.authentication@1`；依赖 `kernel.hosting@1` |
| 特性入口 | `OpenIdConnectSecurityFeature`（清单 `xihan.security.openidconnect`，`role: provider`） |
| 配置节 | `XiHan:Security:OpenIdConnect` |
| 依赖 | `XiHan.Framework.Security.Abstractions`、`Microsoft.IdentityModel.JsonWebTokens`；发现文档与 JWKS 用 `HttpClient` 直接取，不依赖 `Microsoft.IdentityModel.Protocols.*` |
| AOT | 不兼容（`IsAotCompatible` 为 `false`：Microsoft.IdentityModel 未声明 AOT 兼容） |
| 稳定性 | Preview |

## 概念

OpenID Connect 在 OAuth 2.0 之上定义了身份层：身份提供方（Keycloak、Entra ID 等）签发令牌，API 只需验证令牌，一般概念见[基础应用的概念总览](https://basicapp.docs.xihanfun.com/concepts/)。本包做的是 API（资源服务器）这一侧：按 [OpenID Connect 发现](https://openid.net/specs/openid-connect-discovery-1_0.html)取签发者的 `issuer` 与 `jwks_uri`，用 [JWKS](https://www.rfc-editor.org/rfc/rfc7517) 里的公钥验签。它不做登录跳转、不处理授权码，那是前端或网关的事。

`OpenIdConnectSecurityFeature` 登记 `OpenIdConnectOptions`、元数据缓存 `OpenIdConnectMetadataCache`、`Bearer` 方案的 `OpenIdConnectCredentialHandler` 与 Authenticate 阶段的 `AuthenticationMiddleware`。签名密钥来自签发者 JWKS，支持 RS256、ES256 等非对称算法：

> 图：元数据按需取得并缓存：刷新失败沿用旧密钥，从未取到时 503；令牌的 kid 不认识时按需刷新一次，受最短间隔限制

本包只提供认证，装配后顶替 `Security.InMemory` 的认证部分，授权仍由被选中的授权 Provider 承担。本包与 `Security.Jwt` 同一时刻只装配其一。怎么选（完整对比见[认证](/security/authentication#选哪种认证-provider)）：

- 令牌由支持 OpenID Connect 发现的身份提供方签发、要平滑轮换签名密钥、多个应用共用一套登录：用本包。
- 应用自己签发对称密钥签名的令牌：用 [Security.Jwt](/packages/security-jwt)。
- 发布为 Native AOT 的应用不能用本包。

## 快速开始

```bash
dotnet add package XiHan.Framework.Security.OpenIdConnect
```

```csharp
using XiHan.Framework.Security.OpenIdConnect;

// Security.InMemory 让出认证，只保留授权
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<OpenIdConnectSecurityFeature>());
```

```json
{
  "XiHan": {
    "Security": {
      "OpenIdConnect": {
        "Authority": "https://login.example.com/realms/shop",
        "Audience": "orders-api"
      }
    }
  }
}
```

前端或调用方从身份提供方拿到访问令牌后带上它：

```bash
curl -H "Authorization: Bearer <access_token>" http://localhost:5000/whoami
```

首次认证时本包取发现文档与 JWKS，之后命中缓存。`/whoami` 端点的写法见[认证](/security/authentication#快速开始)。

## 配置

| 键（`XiHan:Security:OpenIdConnect`） | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Authority` | `string` | 必填 | 签发者地址，绝对 http / https URI |
| `MetadataAddress` | `string` | `<Authority>/.well-known/openid-configuration` | 发现文档地址 |
| `Issuer` | `string` | 发现文档的 `issuer` | 期望的签发者；签发者始终校验 |
| `Audience` | `string` | 必填 | 期望的受众（本 API 的标识或客户端 ID）；缺少即启动失败 |
| `ValidateAudience` | `bool` | `true` | 是否校验受众；只有签发者只为本 API 签发令牌时才设 `false`，此时不需要 `Audience` |
| `RequireHttpsMetadata` | `bool` | `true` | 发现文档与 JWKS 必须经 HTTPS 取得；只在本地开发时关闭 |
| `ClockSkewSeconds` | `double` | 60 | 有效期校验允许的时钟偏移，可以为 0 |
| `RefreshIntervalSeconds` | `double` | 43200（12 小时） | 元数据自动刷新间隔，必须大于 0 |
| `MinimumRefreshIntervalSeconds` | `double` | 300（5 分钟） | 两次按需刷新的最短间隔，也是刷新失败后沿用旧密钥的时长，必须大于 0 |
| `BackchannelTimeoutSeconds` | `double` | 30 | 取发现文档与 JWKS 的 HTTP 超时，必须大于 0 |
| `NameClaim` | `string` | `sub` | 作为主体 ID 的声明类型 |

配置在装配时读取并核对：缺少 `Authority`、地址不是绝对 http / https URI、时长越界、`ValidateAudience` 为真却没有 `Audience`，都在装配时抛出 `ArgumentException`；`RequireHttpsMetadata` 为真而发现文档地址不是 HTTPS 时抛出 `InvalidOperationException`，不等到第一次认证。`XiHan:Security:RoleClaim` 与 `XiHan:Security:RequireAuthentication` 见 [Security.Abstractions](/packages/security-abstractions#配置)。

## 详细用法

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `OpenIdConnectSecurityFeature` | 特性入口 |
| `OpenIdConnectOptions` | 上表各项（时长为 `TimeSpan`）；`DiscoveryPath`；`ResolveMetadataAddress()` 给出发现文档的最终地址；`EnsureAudience()` 核对受众配置 |
| `OpenIdConnectMetadataCache` | 元数据缓存：`GetAsync`、`RefreshAsync`（受最短间隔限制）、`Current` |
| `OpenIdConnectMetadata` | 一份元数据：`Issuer`、`JwksUri`、`SigningKeys`、`RetrievedAt` |
| `OpenIdConnectCredentialHandler` | `Bearer` 方案的处理器；`SchemeName` = `Bearer` |

### 自带 HTTP 客户端

元数据缓存以 `TryAddSingleton` 登记。需要自带 HTTP 客户端（经代理出网、测试替身）时，在 `AddXiHan` 之前登记自己的实例：

```csharp
using System.Net;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Security.OpenIdConnect;

var options = OpenIdConnectOptions.FromConfiguration(builder.Configuration);
var http = new HttpClient(new SocketsHttpHandler { Proxy = new WebProxy("http://proxy.local:8080") }) { Timeout = options.BackchannelTimeout };

// 先登记：特性里的 TryAddSingleton 看到已有实例就让位
builder.Services.AddSingleton(sp => new OpenIdConnectMetadataCache(options, http, TimeProvider.System, sp.GetRequiredService<ILoggerFactory>()));
builder.AddXiHan(xihan => xihan.UseStandardProfile().UseFeature<OpenIdConnectSecurityFeature>());
```

签发者的地址是运维配置的，取元数据的客户端不经过[出站地址策略](/security/outbound)；签发者在内网时直接可达。

### 手动刷新密钥

签发者紧急轮换密钥后不想等自动刷新时，从容器取缓存调用 `RefreshAsync`（同样受最短间隔限制）：

```csharp
using XiHan.Framework.Security.OpenIdConnect;

public static class OidcMaintenance
{
    // 运维手动触发：签发者紧急轮换密钥后不等自动刷新（仍受最短间隔限制）
    public static async Task<bool> ForceRefreshAsync(OpenIdConnectMetadataCache cache, CancellationToken cancellationToken)
    {
        var refreshed = await cache.RefreshAsync(cancellationToken);
        return refreshed.TryGetValue(out var metadata) && metadata.SigningKeys.Count > 0;
    }
}
```

一般不需要：令牌的 `kid` 不在当前 JWKS 里时，处理器会自己按需刷新一次。

### 声明

令牌的声明按原始类型名进入主体（关闭了入站声明映射）。角色声明的类型要与 `XiHan:Security:RoleClaim` 一致，租户声明的类型要与 `XiHan:MultiTenancy:TenantClaim` 一致；签发者把角色放在别的声明里（如 `roles`、`groups`、带命名空间的声明）时，调整 `RoleClaim` 或在签发者侧加声明映射。主体 ID 取 `NameClaim`，显示名取 `name`；二次验证读 `auth_time`，见[二次验证](/security/authorization#二次验证)。

### 行为与限制

- 签名、`exp` 与有效期始终强制，未签名的令牌拒绝；签发者取 `Issuer` 或发现文档的 `issuer` 并始终校验；受众缺省校验，因为共用身份提供方时，发给别的应用的令牌也由同一签发者签名。
- 校验失败返回 `SECURITY_DENIED_003`，不区分原因、不记日志；读不出的令牌直接拒绝，不为它访问签发者；令牌没有 `NameClaim` 声明同样是 `SECURITY_DENIED_003`（消息键 `security.token.subject_missing`）。
- 元数据首次认证时取得，之后每隔 `RefreshInterval` 刷新；并发认证只发一次请求，其余等待同一结果。令牌的签名密钥不在当前 JWKS 里时按需刷新一次，拿到新的一份才重新校验；两次按需刷新至少间隔 `MinimumRefreshInterval`，伪造的 `kid` 不会让签发者被反复请求。
- 刷新失败时沿用最后一份密钥并记 Warning，`MinimumRefreshInterval` 后再试；从未取到元数据时返回 `SECURITY_UNAVAILABLE_003`（HTTP 503，参数 `authority`）并记 Error，5 秒内不再请求签发者。
- 发现文档缺 `issuer` 或 `jwks_uri`、JWKS 没有签名密钥、`RequireHttpsMetadata` 为真而 `jwks_uri` 不是 HTTPS，都按取数失败处理。
- 缺省 HTTP 客户端的超时取 `BackchannelTimeout`，连接池中的连接每 5 分钟轮换一次，签发者换了 IP 也能跟上。
- 经 ASP.NET Core 宿主时，401 响应带 `WWW-Authenticate` 质询；绕过管道的端点经方案 `XiHan` 复用本处理器。

## 进阶与大型项目

- **密钥轮换**：身份提供方先在 JWKS 里发布新公钥、过一段时间再用它签名，本包在下一次自动刷新或遇到未知 `kid` 时拿到新钥，不用重启、不用改配置。`RefreshIntervalSeconds` 不要设得比身份提供方的轮换预告期更长。
- **签发者不可达**：已有缓存时沿用旧密钥，服务照常；冷启动时签发者不可达，认证返回 503。部署时让实例先能连通签发者再接流量，健康检查里可以先调用一次 `GetAsync` 预热。
- **受众**：每个 API 在身份提供方注册自己的受众，`Audience` 写它；不要为了省事关掉 `ValidateAudience`。
- **多实例**：每个实例各自缓存元数据，互不依赖；实例多时注意身份提供方对 JWKS 端点的限流，`MinimumRefreshIntervalSeconds` 不要设得太小。
- **撤销**：访问令牌在过期前有效，敏感应用把访问令牌有效期设短，由身份提供方的刷新流程负责撤销。

## 扩展与二次开发

- 自带 HTTP 客户端或测试替身：在 `AddXiHan` 之前登记自己的 `OpenIdConnectMetadataCache`（见上文），测试里可以用 `HttpMessageHandler` 替身返回固定的发现文档与 JWKS。
- 在 Bearer 之外再加方案：应用特性登记自己的 `ICredentialHandler`，只依赖 `security.authentication@1`，见[认证](/security/authentication#扩展与二次开发)。
- 需要从令牌之外补充权限（按身份提供方的组映射成本地角色）时，用 `IPermissionGrantSource`，见 [RBAC 授予与条件](/security/grants#用-ipermissiongrantsource-扩展)。

## 常见问题

### 本地开发启动就失败，说元数据地址必须是 HTTPS

本地的身份提供方跑在 `http://localhost` 上时，开发配置里设 `RequireHttpsMetadata` 为 `false`。生产环境不要关。

### 所有请求都是 503

从未取到过元数据：签发者不可达、发现文档地址不对，或 JWKS 没有签名密钥。看日志类别 `XiHan.Framework.Security.OpenIdConnect.OpenIdConnectMetadataCache` 的 Error，核对 `Authority` / `MetadataAddress` 与网络。

### 令牌是对的，还是 401

依次核对：令牌的 `aud` 是否等于 `Audience`（Entra ID 的访问令牌常是 `api://<客户端 ID>`）；`iss` 是否与发现文档的 `issuer` 完全一致（注意末尾斜杠）；令牌有没有 `sub`；服务器时钟是否准确。

### 角色在令牌里，权限判定还是 403

身份提供方的角色多半不在 `role` 声明里。把 `XiHan:Security:RoleClaim` 改成实际的声明类型，或在身份提供方配声明映射。

## 延伸阅读

- 指南：[认证](/security/authentication)、[授权与权限](/security/authorization)
- 包参考：[Security.Abstractions](/packages/security-abstractions)、[Security.Jwt](/packages/security-jwt)、[Security.InMemory](/packages/security-inmemory)
- 规范：RFC-0008《认证与授权》
- 外部：[OpenID Connect Core](https://openid.net/specs/openid-connect-core-1_0.html)、[OpenID Connect Discovery](https://openid.net/specs/openid-connect-discovery-1_0.html)、[RFC 7517 JWK](https://www.rfc-editor.org/rfc/rfc7517)、[RFC 6750 Bearer 令牌](https://www.rfc-editor.org/rfc/rfc6750)
