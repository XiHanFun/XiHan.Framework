来源：https://framework.docs.xihanfun.com/security/authentication

# 认证

这一页讲调用凭据怎样变成主体：Authenticate 阶段怎样工作、ApiKey / JWT / OpenID Connect 三种认证 Provider 怎样选和配、认证失败时协议上怎样质询，以及怎样写自己的凭据处理器。读完你能让应用识别出调用方是谁，把开发用的 ApiKey 换成生产用的令牌，并看懂 401 响应。阅读前先了解[执行管道](/startup/pipeline)与[调用上下文](/startup/invocation-context)。

## 概念

认证回答「调用方是谁」，授权回答「他能不能做」（见[授权与权限](/security/authorization)）。JWT、OAuth 2.0、OpenID Connect 这些通用概念在[基础应用的概念总览](https://basicapp.docs.xihanfun.com/concepts/)里讲；这里只说框架怎样把它们接进内核。

如果让每个协议宿主各自解析令牌，HTTP、gRPC、MCP、命令行就有四套校验逻辑，换一种认证方式要改四处；让业务代码自己校验，每个处理器都要重复一遍。框架把认证放在内核管道的 Authenticate 阶段，分三个角色：

1. 宿主在 Ingress 阶段把协议里的凭据原样放进调用上下文（`SetCredential`），自己不解释它。
2. Authenticate 阶段的 `AuthenticationMiddleware` 按方案名找到 `ICredentialHandler`，由它把凭据变成主体 `Principal`。
3. 主体写进安全上下文 `SecurityContext.Principal`，之后的阶段只读。

> 图：凭据由宿主原样放进调用上下文，Authenticate 阶段按方案名交给处理器换成主体，之后的阶段只读安全上下文

认证是能力 `security.authentication@1`。换认证方式就是换 Provider，宿主与业务代码不动；同一个处理器服务 HTTP、gRPC、MCP 与命令行。认证在内核管道里完成，不依赖 ASP.NET Core 的认证中间件，只有[绕过管道的端点](#绕过管道的端点)才借用 ASP.NET Core 的认证方案。

### 凭据

凭据是 `AuthenticationCredential`：方案 `Scheme`（如 `Bearer`、`ApiKey`，比较时不区分大小写）与值 `Value`。`AuthenticationCredential.TryParse` 解析 `<scheme> <value>` 形式，方案或值为空都不算凭据；`ToString()` 把值显示为 `***`，不会进日志。

| 宿主 | 凭据从哪来 |
| --- | --- |
| ASP.NET Core（HTTP、gRPC、MCP） | `Authorization` 头；没有时，请求路径落在登记的查询串令牌路径下才取查询串 `access_token`，作为 `Bearer` 凭据 |
| 命令行 | `--authorization '<scheme> <value>'`，或环境变量 `XIHAN_AUTHORIZATION` |

`Authorization` 头格式不对（如只有 `Bearer`）时视为没有凭据，调用按匿名继续。

### 主体

`Principal` 是不可变的记录：

| 成员 | 说明 |
| --- | --- |
| `Id` | 主体 ID；匿名主体为 `null` |
| `AuthenticationScheme` | 认证方案；匿名主体为 `null` |
| `IsAuthenticated` | `Id` 与方案都有值；为真时编译器知道 `Id` 不为 `null` |
| `DisplayName` | 显示名 |
| `Claims` | 声明列表（`KeyValuePair<string, string>`），同一类型可以有多个值 |
| `ClaimValues(type)` | 取某类型的全部声明值，类型按序数比较 |
| `HasClaim(type, value)` | 是否有这条声明 |

声明按原始类型名保留（`sub`、`role`、`tenant`），不映射成 .NET 的长类型 URI。匿名主体是 `Principal.Anonymous`，匿名无租户的安全上下文是 `SecurityContext.Anonymous`。

### 选哪种认证 Provider

> 图：三种认证 Provider 提供同一个能力 security.authentication@1，区别在令牌由谁签发、密钥怎么管

| 包 | 方案 | 清单角色 | 说明 |
| --- | --- | --- | --- |
| `Security.InMemory` | `ApiKey` | `default` | 主体与 key 写在配置里；`Profiles.Standard` 已包含 |
| `Security.Jwt` | `Bearer` | `provider` | 校验应用自己签发、HS256 对称密钥签名的令牌 |
| `Security.OpenIdConnect` | `Bearer` | `provider` | 校验外部身份提供方签发的令牌，签名密钥取自 JWKS |

选择建议：

- 开发、原型、自动化测试：用 Standard 组合包自带的 ApiKey，不用装任何东西。
- 生产环境优先用 OpenID Connect：登录、多因素、密钥轮换都交给身份提供方，多个服务共用同一套身份，本服务只持有公钥。
- 只有一个服务、登录由它自己做、不想引入身份提供方时用 JWT。签发与校验共用一把对称密钥，持有它的任何一方都能签出有效令牌，密钥轮换要重新部署（见[进阶与大型项目](#进阶与大型项目)）。
- 发布为 Native AOT 的应用只能用 ApiKey 或自己的凭据处理器：两个令牌 Provider 依赖的 `Microsoft.IdentityModel` 未声明 AOT 兼容。

`Security.Jwt` 与 `Security.OpenIdConnect` 只校验令牌，不签发令牌。两者都提供 `security.authentication@1`，同一时刻只装配其一；装配其中之一后，`Security.InMemory` 让出认证、只保留授权（RBAC 授予存储）。

## 快速开始

`Security.InMemory` 把主体与 API Key 写在配置里，凭据是 `Authorization: ApiKey <key>`。下面的主体来自 `framework/samples/SimpleApp`：

```json
{
  "XiHan": {
    "MultiTenancy": { "Tenants": { "acme": { "DisplayName": "Acme Corp" } } },
    "Security": {
      "InMemory": {
        "Principals": {
          "alice": { "ApiKey": "dev-alice-key", "DisplayName": "Alice", "Roles": "editor", "Tenant": "acme" },
          "bob": { "ApiKey": "dev-bob-key", "DisplayName": "Bob", "Roles": "viewer", "Tenant": "acme" },
          "relay": { "ApiKey": "dev-relay-key", "DisplayName": "Event Relay", "Roles": "event-relay" }
        }
      }
    }
  }
}
```

节名是主体 ID；`ApiKey` 必填，至少 8 个字符，不能有孤立的代理项；`Roles` 逗号分隔；`Claims:*` 下的键值作为附加声明。主体的 `Tenant` 要在 `XiHan:MultiTenancy:Tenants` 里登记：带没登记的租户的请求以 404 `MULTITENANCY_NOTFOUND_001` 结束，见[租户解析](/multi-tenancy/resolution)。各键的完整说明见 [Security.InMemory](/packages/security-inmemory#配置)。

Standard 组合包已含 `Security.InMemory`，不用再装配特性。接在[第一个应用](/getting-started/first-app)换成 Standard 组合后的 `Program.cs` 上，在 `app.UseXiHan()` 之后多一个端点：

```csharp
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Kernel.Security;

// 经 UseXiHan() 的端点在 Handle 阶段内执行，主体已由 Authenticate 阶段写进安全上下文
app.MapGet("/whoami", (HttpContext http) =>
{
    var security = http.FindXiHanContext().ValueOrThrow().GetSecurity();
    return security.Principal.IsAuthenticated
        ? $"{security.Principal.Id} ({security.Principal.AuthenticationScheme}) @ {security.Tenant?.Id ?? "-"}"
        : "anonymous";
});
```

```bash
curl -H "Authorization: ApiKey dev-alice-key" http://localhost:5000/whoami   # alice (ApiKey) @ acme
curl http://localhost:5000/whoami                                            # anonymous
curl -i -H "Authorization: ApiKey wrong-key" http://localhost:5000/whoami    # 401，WWW-Authenticate: ApiKey
```

操作契约的处理器从传进来的调用上下文读同样的东西：`context.GetSecurity().Principal`。

::: warning 内存安全只用于开发与测试
API Key 明文写在配置里，主体与授予都在进程内存中，重启即恢复为配置内容。生产环境换成 JWT 或 OpenID Connect 认证，授予换成 `Security.Database`，见 [RBAC 授予与条件](/security/grants)。
:::

## 详细用法

### Authenticate 阶段

`AuthenticationMiddleware` 的处理顺序：

1. 调用上下文里没有凭据：保持匿名，跳到最后一步。
2. 在容器里的全部 `ICredentialHandler` 中按方案名（不区分大小写）找第一个匹配者；找不到返回 `SECURITY_VALIDATION_001`。
3. 处理器返回 `Result<Principal>`。凭据无效、过期、签名不符一律返回 `SECURITY_DENIED_003`，不区分原因对外暴露；处理器内部的基础设施故障以异常抛出，由内核转成失败结果。
4. 认证成功：写入新的安全上下文，保留已有的租户。
5. `RequireAuthentication` 为真且主体仍是匿名：返回 `SECURITY_DENIED_001`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Security:RequireAuthentication` | `bool` | `false` | 为真时匿名调用在 Authenticate 阶段就被拒绝 |
| `XiHan:Security:RoleClaim` | `string` | `role` | 承载角色的声明类型，授权检查器按它取角色 |

`RequireAuthentication` 缺省为假：匿名调用放行，由各操作的授权要求决定是否需要登录；既没写授权要求、又没打开它的操作对匿名开放，见[授权与权限](/security/authorization)。

### ApiKey

`ApiKeyCredentialHandler` 逐条做常量时间比较，不用字典查找，耗时不随匹配位置泄露信息；比的是严格编码成 UTF-8 的字节，两个只差在孤立代理项上的 key 不会被当成同一个；找不到返回 `SECURITY_DENIED_003`。认证成功的主体按顺序带上：每个角色一条 `RoleClaim` 类型的声明、一条租户声明（有 `Tenant` 时，类型取 `XiHan:MultiTenancy:TenantClaim`，缺省 `tenant`）、附加声明。主体数上限 `XiHan:Security:InMemory:MaxPrincipals`，缺省 1000。

### JWT

`Security.Jwt` 校验应用自己签发的 `Bearer` 令牌。`AddXiHan` 多一个特性：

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
        "Audience": "orders-api",
        "ClockSkewSeconds": 60
      }
    }
  }
}
```

`Secret` 必填，按严格的 UTF-8 编码后至少 32 字节；`Issuer` 与 `Audience` 配置了才校验；签名、`exp` 与有效期始终强制校验。主体 ID 取 `NameClaim`（缺省 `sub`）声明，令牌里没有这条声明同样返回 `SECURITY_DENIED_003`（消息键 `security.token.subject_missing`）；显示名取 `name` 声明；令牌的全部声明按原始类型名进入主体，所以角色声明的类型要与 `XiHan:Security:RoleClaim` 一致，租户声明的类型要与 `XiHan:MultiTenancy:TenantClaim` 一致。各键的类型与缺省值见 [Security.Jwt](/packages/security-jwt#配置)。

框架不签发令牌。开发与测试时可以用 `Microsoft.IdentityModel.JsonWebTokens`（`Security.Jwt` 已经依赖它）以同一个 `Secret` 签一个：

```csharp
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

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

密钥放在用户机密、环境变量或远程配置里，不进仓库，见[远程配置与密钥](/configuration/remote)。

### OpenID Connect

`Security.OpenIdConnect` 校验外部身份提供方签发的 `Bearer` 令牌，签名密钥从签发者的发现文档与 JWKS 取得。装配方式与 JWT 相同，换成 `UseFeature<OpenIdConnectSecurityFeature>()`：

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

`Authority`（签发者地址）必填，`Audience`（期望的受众）在缺省校验受众时也必填，没有即启动失败；签发者始终校验。发现文档缺省必须经 HTTPS 取得，本地开发时用 `RequireHttpsMetadata: false` 关闭。其余键见 [Security.OpenIdConnect](/packages/security-openidconnect#配置)。

元数据按需取得并缓存：首次认证时取发现文档与 JWKS；令牌的 `kid` 不在 JWKS 里时（签发者轮换了密钥）按需刷新一次再校验，刷新有最短间隔，伪造的 `kid` 不会让签发者被反复请求。刷新失败时沿用最后一份密钥；从未取到元数据时返回 `SECURITY_UNAVAILABLE_003`（HTTP 503）。读不出的令牌直接返回 `SECURITY_DENIED_003`，不为它访问签发者。主体与声明的映射与 JWT 相同。

### 凭据无效与 401 质询

认证失败与无权限在协议上分开：`SECURITY_DENIED_001`（未认证）与 `SECURITY_DENIED_003`（凭据无效）是认证失败，客户端据此刷新凭据或重新登录；其余 `DENIED` 是已认证但无权限（二次验证的 `SECURITY_DENIED_007` 也是 401，见[二次验证](/security/authorization#二次验证)）。

| 错误码 | HTTP | `WWW-Authenticate` | gRPC |
| --- | --- | --- | --- |
| `SECURITY_DENIED_001` 未认证 | 401 | 按已装配的认证处理器逐个质询方案名（如 `Bearer`、`ApiKey`），去重，不带错误参数 | `Unauthenticated` |
| `SECURITY_DENIED_003` 凭据无效 | 401 | 只质询请求出示的方案：Bearer 为 `Bearer error="invalid_token"`，其他方案只写方案名 | `Unauthenticated` |
| `SECURITY_DENIED_002`、`SECURITY_DENIED_004` | 403 | 无 | `PermissionDenied` |
| `SECURITY_VALIDATION_001` 方案不支持 | 400 | 无 | `InvalidArgument` |

质询头在 `UseXiHan()` 写错误响应时加上（MCP 端点同样经过它），不带 `error_description`，与「不区分原因对外暴露」一致。gRPC 的尾部元数据仍带 `xihan-error-code`。命令行宿主按错误码种类给退出码，`DENIED` 为 4。

### 绕过管道的端点

SignalR Hub、Server-Sent Events 这类长连接端点不经内核管道，Authenticate 阶段管不到它们。`Hosting.AspNetCore` 提供 ASP.NET Core 认证方案 `XiHan`，把这类端点的凭据交给内核已装配的同一个 `ICredentialHandler`，JWT、OpenID Connect、ApiKey 都适用，校验项只有一份：

- 只认带 `PipelineBypassMetadata` 的端点；普通请求仍由管道认证，不会被认证两次。
- 凭据按宿主的同一规则取：先 `Authorization` 头，没有时只在 `QueryTokenPaths` 登记的路径前缀下接受查询串 `access_token`。查询串令牌会进访问日志与代理日志，只给带不了请求头的客户端（浏览器的 WebSocket 与 EventSource）用。
- 认证成功后按登记顺序调用应用的 `IInvocationAuthenticationFilter`，任一返回失败即认证失败；会话门禁在这里由应用实现。
- 主体转成 `ClaimsPrincipal`，声明按原始类型名保留，另加一条 `ClaimTypes.NameIdentifier` 承载主体 ID。

装配写法、查询串令牌路径、会话过滤器与在 Hub 里发起内核调用的完整示例见[端点里使用框架](/web/endpoints)与[实时通信](/web/realtime)。

## 进阶与大型项目

- **密钥轮换**：`Security.Jwt` 只有一个 `Secret`，换密钥即让旧令牌全部失效，要配合短有效期的访问令牌与刷新令牌，在低峰期滚动发布；需要无感轮换时改用 OpenID Connect，签发者在 JWKS 里同时发布新旧公钥，本服务按 `kid` 自动刷新。
- **多实例**：三种 Provider 都不在进程间共享状态，令牌校验在每个实例本地完成，扩容不需要额外配置。OpenID Connect 的元数据缓存每个实例各一份，冷启动的实例各自取一次 JWKS。
- **令牌内容**：令牌里的角色在有效期内不会变，角色收回要等令牌过期。权限不要写进令牌，按角色与授予在服务端判定（见 [RBAC 授予与条件](/security/grants)），撤销立即生效。
- **最小权限**：服务之间的调用用单独的服务主体（客户端凭据或 ApiKey），只授予它需要的权限码；不要复用人的令牌。
- **审计与排查**：对外一律是 `SECURITY_DENIED_003`，处理器不把具体原因写进响应，也不另记日志。排查时在受控环境里解出令牌的载荷，核对 `exp`、`iss`、`aud` 与 `NameClaim`。认证成功的主体 ID 随调用进入审计记录，见[审计](/common/auditing)。
- **全局要求登录**：内部服务可以把 `RequireAuthentication` 设为真，匿名调用在 Authenticate 阶段就被拒绝；对外服务通常保持假，由操作上的授权要求决定，健康检查等端点不受影响。

## 扩展与二次开发

`ICredentialHandler` 是认证的扩展点：一个方案名、一个 `AuthenticateAsync`。下面的处理器接受 `Authorization: Service <token>`，供内部服务调用：

```csharp
using System.Security.Cryptography;
using System.Text;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions;
using XiHan.Framework.Security.Abstractions.Authentication;

public sealed class ServiceTokenHandler(ServiceTokenOptions options) : ICredentialHandler
{
    public const string SchemeName = "Service";

    public string Scheme => SchemeName;

    public ValueTask<Result<Principal>> AuthenticateAsync(AuthenticationCredential credential, InvocationContext context)
    {
        // 定长比较：耗时不随匹配位置变化
        var presented = Encoding.UTF8.GetBytes(credential.Value);
        foreach (var (serviceId, token) in options.Tokens)
        {
            if (CryptographicOperations.FixedTimeEquals(presented, Encoding.UTF8.GetBytes(token)))
            {
                var principal = new Principal(serviceId, SchemeName) { DisplayName = serviceId, Claims = [new("role", "service")] };
                return ValueTask.FromResult(Result.Success(principal));
            }
        }

        // 不区分原因：一律是凭据无效
        return ValueTask.FromResult(Result.Failure<Principal>(Error.Denied(SecurityErrors.InvalidCredential, SecurityMessages.InvalidToken)));
    }
}

public sealed record ServiceTokenOptions(IReadOnlyDictionary<string, string> Tokens);
```

在应用特性的 `Configure` 里登记 `context.Services.AddSingleton<ICredentialHandler, ServiceTokenHandler>()`。中间件按方案名在全部处理器里匹配，所以它与已选中的 JWT 或 ApiKey 处理器并存：应用特性只声明依赖 `security.authentication@1`，不声明提供它，否则会与 `Security.Jwt` 争同一个能力。要点：

- 失败返回 `SECURITY_DENIED_003`，不区分原因；基础设施故障（取不到密钥）抛异常或返回 `UNAVAILABLE` 种类的错误，不要伪装成凭据无效。
- 处理器是单例，会被并发调用；比对秘密用定长比较。
- 角色写成 `XiHan:Security:RoleClaim` 类型的声明、租户写成 `XiHan:MultiTenancy:TenantClaim` 类型的声明，授权与租户解析才认得。
- 要替换整个认证能力（例如对接另一种令牌格式且不保留 ApiKey），写一个提供 `security.authentication@1` 的 Provider 特性，在 `Configure` 里登记处理器并 `context.AddMiddleware<AuthenticationMiddleware>(PipelineStage.Authenticate)`，写法见[写一个 Provider](/extending/provider)。

## 常见问题

### 为什么令牌有效却被 401

依次检查：方案是不是 `Bearer`（`Authorization: Bearer <token>`）；`Secret` 是否一致且至少 32 字节；令牌里有没有 `NameClaim`（缺省 `sub`）声明；`Issuer` / `Audience` 配了就会校验；时钟偏移是否超过 `ClockSkewSeconds`。对外一律是 `SECURITY_DENIED_003`。

### 能同时接受 ApiKey 和 Bearer 吗

能。装配 `Security.Jwt` 后内存实现让出认证，但它的主体配置（`InMemorySecurityOptions`）仍在容器里。应用特性补登记主体存储与 ApiKey 处理器即可，`Bearer` 与 `ApiKey` 各自按方案名匹配：

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XiHan.Framework.Security.Abstractions.Authentication;
using XiHan.Framework.Security.InMemory;

// 应用特性的 Configure 里
context.Services.TryAddSingleton<InMemoryPrincipalStore>();
context.Services.AddSingleton<ICredentialHandler, ApiKeyCredentialHandler>();
```

这个特性的清单只依赖 `security.authentication@1`，并且 `Security.InMemory` 仍要装配（Standard 组合包已包含）。

### 怎样用 Cookie 或 Session 认证

框架没有 Cookie 认证 Provider：内核管道服务四种宿主，凭据模型是 `<scheme> <value>`。浏览器端应用用令牌（BFF 模式下由后端把 Cookie 换成令牌再调用），或者自己实现一个 `ICredentialHandler`，并在宿主的 Ingress 把 Cookie 翻译成凭据放进调用上下文。

### 本地开发时 OpenID Connect 报 503

`SECURITY_UNAVAILABLE_003` 表示从未取到元数据。核对 `Authority` 能否从本机访问；身份提供方跑在本机 HTTP 上时把 `RequireHttpsMetadata` 设为 `false`；经代理出网时登记自带 `HttpClient` 的元数据缓存，见 [Security.OpenIdConnect](/packages/security-openidconnect)。

### 匿名调用为什么也能执行操作

`RequireAuthentication` 缺省为假，操作契约上又没写权限码或策略。给操作加上 `Permission` 或 `Policy`，或者打开全局要求，见[授权与权限](/security/authorization)。

## 延伸阅读

- 包参考：[Security.Abstractions](/packages/security-abstractions)、[Security.InMemory](/packages/security-inmemory)、[Security.Jwt](/packages/security-jwt)、[Security.OpenIdConnect](/packages/security-openidconnect)、[Hosting.AspNetCore](/packages/hosting-aspnetcore)
- 错误码：[Security.Abstractions](/packages/security-abstractions#错误码)
- 相关章节：[通行密钥](/security/webauthn)、[租户解析与隔离](/multi-tenancy/resolution)、[端点里使用框架](/web/endpoints)、[命令行宿主](/protocols/command-line)
- 规范：RFC-0008《认证与授权》
- 外部：[RFC 6750 Bearer 令牌用法](https://www.rfc-editor.org/rfc/rfc6750)、[RFC 7519 JSON Web Token](https://www.rfc-editor.org/rfc/rfc7519)、[OpenID Connect Core 1.0](https://openid.net/specs/openid-connect-core-1_0.html)、[JSON Web Token（维基百科）](https://zh.wikipedia.org/wiki/JSON_Web_Token)
- 下一步：[授权与权限](/security/authorization)
