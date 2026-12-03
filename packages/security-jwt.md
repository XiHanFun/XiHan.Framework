来源：https://framework.docs.xihanfun.com/packages/security-jwt

# XiHan.Framework.Security.Jwt

认证的 JWT Provider：校验用对称密钥（HMAC）签名的 `Bearer` 令牌（签名、有效期、签发者、受众），把令牌映射为主体，提供 `security.authentication@1`。适用于令牌由应用自己的登录服务签发的场景。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Security.Jwt` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `security.authentication@1`；依赖 `kernel.hosting@1` |
| 特性入口 | `JwtSecurityFeature`（清单 `xihan.security.jwt`，`role: provider`） |
| 配置节 | `XiHan:Security:Jwt` |
| 依赖 | `XiHan.Framework.Security.Abstractions`、`Microsoft.IdentityModel.JsonWebTokens` |
| AOT | 不兼容（`IsAotCompatible` 为 `false`：Microsoft.IdentityModel 未声明 AOT 兼容） |
| 稳定性 | Preview |

## 概念

JWT 是自带签名的令牌，服务端验签即可信任其中的声明，不用查会话表；一般概念见[基础应用的概念总览](https://basicapp.docs.xihanfun.com/concepts/)与 [RFC 7519](https://www.rfc-editor.org/rfc/rfc7519)。本包只**校验**令牌，不签发：签发由应用的登录服务完成，签名密钥、签发者与受众与这里的配置保持一致。

`JwtSecurityFeature` 登记 `JwtOptions`、`Bearer` 方案的 `JwtCredentialHandler` 与 Authenticate 阶段的 `AuthenticationMiddleware`。处理器用 `JsonWebTokenHandler` 校验令牌，关闭入站声明映射（`MapInboundClaims = false`），声明按 JWT 原始类型名（`sub`、`role`、`tenant`）进入主体，与 ApiKey 处理器的声明形态一致：

> 图：JwtCredentialHandler 的校验：任何一步不过都返回同一个 SECURITY_DENIED_003，不向调用方区分原因

本包只提供认证。装配后顶替 `Security.InMemory` 的认证部分，授权仍由被选中的授权 Provider 承担（缺省 `Security.InMemory`，或 `Security.Database`）。本包与 `Security.OpenIdConnect` 都提供 `security.authentication@1`，同一时刻只装配其一。

怎么选（完整对比见[认证](/security/authentication#选哪种认证-provider)）：

- 应用自己签发令牌、签发方与校验方共享一把对称密钥：用本包。
- 令牌来自 Keycloak、Entra ID 这类身份提供方，签名密钥要从 JWKS 取、能平滑轮换：用 [Security.OpenIdConnect](/packages/security-openidconnect)。
- 发布为 Native AOT 的应用不能用本包（也不能用 OpenIdConnect），认证用 `Security.InMemory` 或自己写的凭据处理器。

## 快速开始

```bash
dotnet add package XiHan.Framework.Security.Jwt
```

```csharp
using XiHan.Framework.Security.Jwt;

// 显式 Provider 顶替内存实现的认证部分；授权仍由 Security.InMemory 承担
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<JwtSecurityFeature>());
```

```json
{
  "XiHan": {
    "Security": {
      "Jwt": {
        "Secret": "dev-only-signing-key-change-me-0123456789",
        "Issuer": "https://localhost:5001",
        "Audience": "orders-api"
      }
    }
  }
}
```

开发时用同一个 `Secret` 签发一个令牌试一下：

```csharp
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

// 开发与测试用：以同一个 Secret 签发 HS256 令牌，生产环境由登录服务或身份提供方签发
public static class DevTokens
{
    public static string Issue(string secret, string userId, string role, string tenant, TimeProvider clock)
    {
        var now = clock.GetUtcNow();
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = "https://localhost:5001",
            Audience = "orders-api",
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = now.AddMinutes(30).UtcDateTime,
            Claims = new Dictionary<string, object>
            {
                ["sub"] = userId,
                ["role"] = role,
                ["tenant"] = tenant,
                // 二次验证读它：本次登录完成验证的时刻（Unix 秒）
                ["auth_time"] = now.ToUnixTimeSeconds(),
            },
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)), SecurityAlgorithms.HmacSha256),
        };
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }
}
```

```bash
curl -H "Authorization: Bearer <token>" http://localhost:5000/whoami   # alice (Bearer) @ acme
```

`/whoami` 端点的写法见[认证](/security/authentication#快速开始)。

## 配置

| 键（`XiHan:Security:Jwt`） | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Secret` | `string` | 必填 | 对称密钥，按严格的 UTF-8 编码后至少 32 字节（`JwtOptions.MinSecretBytes`），不能有孤立的代理项；缺失、过短或有孤立的代理项时装配即抛出 `ArgumentException` |
| `Issuer` | `string` | 不校验 | 配置了才校验签发者 |
| `Audience` | `string` | 不校验 | 配置了才校验受众 |
| `ClockSkewSeconds` | `double` | 60 | 有效期校验允许的时钟偏移，可以为 0，不能为负 |
| `NameClaim` | `string` | `sub` | 作为主体 ID 的声明类型，不能为空白 |

`XiHan:Security:RoleClaim`（角色声明类型）与 `XiHan:Security:RequireAuthentication` 见 [Security.Abstractions](/packages/security-abstractions#配置)。密钥不要写进提交到仓库的配置文件，生产环境从环境变量（`XiHan__Security__Jwt__Secret`）或密钥库注入同名配置键；`JwtOptions.ToString()` 会把 `Secret` 打码。

## 详细用法

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `JwtSecurityFeature` | 特性入口 |
| `JwtOptions` | `Secret`、`Issuer`、`Audience`、`ClockSkew`、`NameClaim`；`FromConfiguration` 读取上表 |
| `JwtCredentialHandler` | `Bearer` 方案的处理器；`SchemeName` = `Bearer` |

### 令牌要带什么

| 声明 | 是否必须 | 用途 |
| --- | --- | --- |
| `sub`（或 `NameClaim` 配置的类型） | 必须 | 主体 ID |
| `exp` | 必须 | 过期时间 |
| `iss`、`aud` | 配置了 `Issuer` / `Audience` 时必须 | 签发者与受众 |
| `XiHan:Security:RoleClaim` 的类型（缺省 `role`） | 可选 | RBAC 判定的角色，可以多条 |
| `XiHan:MultiTenancy:TenantClaim` 的类型（缺省 `tenant`） | 可选 | Tenant 阶段识别所属租户 |
| `name` | 可选 | 显示名 |
| `auth_time` | 可选 | 二次验证的认证时刻，见[二次验证](/security/authorization#二次验证) |
| `act` | 可选 | 代为操作的身份；带它的令牌不能执行要求二次验证的操作 |

令牌里的全部声明都进入主体，处理器里用 `principal.ClaimValues(type)` 读取。

### 在测试里直接校验

不经宿主直接调用处理器，调用上下文取自测试基座 `XiHan.Framework.Testing`：

```csharp
using XiHan.Framework.Security.Abstractions.Authentication;
using XiHan.Framework.Security.Jwt;
using XiHan.Framework.Testing;

public static class TokenCheck
{
    public static async Task<string?> SubjectOfAsync(string token, CancellationToken cancellationToken)
    {
        var handler = new JwtCredentialHandler(new JwtOptions { Secret = "dev-only-signing-key-change-me-0123456789", Audience = "orders-api" });
        // 取消与截止时间在调用上下文的令牌上，处理器不另收令牌
        var context = TestInvocationContext.Create(cancellationToken: cancellationToken);
        var result = await handler.AuthenticateAsync(new AuthenticationCredential(JwtCredentialHandler.SchemeName, token), context);
        return result.IsSuccess ? result.ValueOrThrow().Id : null;
    }
}
```

### 行为与限制

- 签名与 `exp` 始终强制，未签名的令牌直接拒绝；签发者与受众只在配置了才校验。只有一把密钥，没有按 `kid` 选钥。
- 任何校验失败都返回 `SECURITY_DENIED_003`（消息键 `security.token.invalid`），不区分原因、也不记日志；令牌没有 `NameClaim` 声明同样返回 `SECURITY_DENIED_003`（消息键 `security.token.subject_missing`，参数 `claim`）。
- 经 ASP.NET Core 宿主时，无效令牌是 401 并带 `WWW-Authenticate: Bearer error="invalid_token"`，没有令牌而操作要求登录时是 401 并带 `WWW-Authenticate: Bearer`。
- 容器里有 `Bearer` 方案的处理器时，`Protocols.Http` 发布的 OpenAPI 文档带 `bearer` 安全方案与全局 `security`。
- 绕过管道的端点（SignalR Hub 等）经 ASP.NET Core 方案 `XiHan` 复用本处理器，见[端点里使用框架](/web/endpoints)。

## 进阶与大型项目

- **密钥轮换**：只有一把密钥，换密钥的那一刻旧令牌全部失效。把访问令牌的有效期设短（如 15–30 分钟）并配刷新令牌，换密钥时用户只需刷新一次；需要新旧密钥并存、平滑轮换时改用 OpenID Connect（JWKS 可以同时发布多把公钥）。
- **密钥强度与保管**：密钥至少 32 字节的随机值（不要用口令短语），签发方与所有校验实例从同一个密钥库读取，不进仓库与镜像。
- **受众与签发者**：生产环境配上 `Issuer` 与 `Audience`，避免别的系统用同一把密钥签的令牌被本服务接受。
- **撤销**：JWT 在过期前一直有效。需要立即撤销（封号、改密码）时，短有效期 + 刷新时检查用户状态；或在 `IPermissionFilter` 里按用户状态收窄权限。
- **多实例**：校验是无状态的，各实例只要配置同一把密钥即可，不需要共享会话。
- **时钟**：各实例的时钟要同步，`ClockSkewSeconds` 只用来吸收小偏差，不要调大来掩盖时钟问题。

## 扩展与二次开发

- 在 Bearer 之外再加方案（服务间令牌、签名请求）：应用特性登记自己的 `ICredentialHandler`，只依赖 `security.authentication@1`、不声明提供它，见[认证](/security/authentication#扩展与二次开发)。
- 不要再登记第二个 `Bearer` 方案的处理器：方案名重复时只有一个会被选中。要同时接受自签令牌与身份提供方的令牌时，不装本包，写一个自己的 `Bearer` 处理器按签发者分别校验。
- 声明映射：处理器不改声明类型。身份提供方的角色在别的声明里时，改 `XiHan:Security:RoleClaim`，或在签发侧加声明映射。

## 常见问题

### 令牌是对的，还是 401

依次核对：签名密钥与签发方是否同一把（注意 UTF-8 编码后的字节）；`exp` 是否已过期或服务器时钟偏差超过 `ClockSkewSeconds`；配置了 `Issuer` / `Audience` 时令牌的 `iss` / `aud` 是否完全一致；令牌里有没有 `sub`。处理器不记录原因，可以用上面的 `TokenCheck` 在测试里复现。

### 角色写在令牌里，权限判定还是 403

检查器按 `XiHan:Security:RoleClaim`（缺省 `role`）取角色，角色名区分大小写；令牌里的角色在 `roles` 或带命名空间的声明里时改这个配置。

### 启动报 `Secret` 太短

`Secret` 按 UTF-8 编码后至少 32 字节。用随机生成的长密钥，不要用短口令。

### 能和 ApiKey 一起用吗

装了本包后 `Security.InMemory` 让出认证，ApiKey 方案就没有登记；要两者并存，在应用特性里补登记 ApiKey 处理器，见[认证](/security/authentication#常见问题)。

## 延伸阅读

- 指南：[认证](/security/authentication)、[授权与权限](/security/authorization)
- 包参考：[Security.Abstractions](/packages/security-abstractions)、[Security.OpenIdConnect](/packages/security-openidconnect)、[Security.InMemory](/packages/security-inmemory)、[Hosting.AspNetCore](/packages/hosting-aspnetcore)
- 规范：RFC-0008《认证与授权》
- 外部：[RFC 7519 JWT](https://www.rfc-editor.org/rfc/rfc7519)、[RFC 6750 Bearer 令牌](https://www.rfc-editor.org/rfc/rfc6750)、[JSON Web Token（维基百科）](https://zh.wikipedia.org/wiki/JSON_Web_Token)
