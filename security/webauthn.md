来源：https://framework.docs.xihanfun.com/security/webauthn

# 通行密钥

这一页讲怎样让用户用通行密钥（WebAuthn）登录：依赖方要做的两次仪式、框架替你做的核对、应用要自己保存的状态、浏览器侧的写法，以及每种失败意味着什么。读完你能在应用里加上「用通行密钥登录」，并把它用作二次验证。阅读前先读[认证](/security/authentication)。

## 概念

密码会被撞库、钓鱼和泄露，验证码依赖短信与邮件。通行密钥把一对密钥放在用户的设备里（或随账号同步），登录时设备先验证本人（指纹、面容、PIN），再用私钥签一个一次性的挑战；服务端只存公钥，被拖库也没有可用的秘密。浏览器把签名限定在注册时的域名下，钓鱼站点拿不到可用的签名。协议本身的介绍见 [MDN 的 Web Authentication API](https://developer.mozilla.org/zh-CN/docs/Web/API/Web_Authentication_API)。

服务端的工作是协议层的：生成选项、核对客户端数据、解析 CBOR 编码的认证器数据与 COSE 公钥、验签、看签名计数。这些与业务无关，框架做成能力 `security.webauthn@1`，参考实现 `Security.WebAuthn` 的 `WebAuthnCeremonies`。它是无状态的，职责这样分：

| 谁 | 负责 |
| --- | --- |
| `WebAuthnCeremonies` | 生成选项、按规范顺序核对响应、给出结果或带 `reason` 的错误 |
| 应用 | 保存挑战（一次性、有时限）、存储凭据与所属用户、凭据的命名与停用、核对通过后建立会话或签发令牌 |
| 浏览器 | 调用认证器，把选项还原成二进制、把响应转成 JSON |

通行密钥不是一个凭据处理器：核对通过只说明「这个人持有这把凭据」，登录之后怎样识别他（会话、JWT）仍由[认证](/security/authentication)那一套负责。

### 两次仪式

| 仪式 | 服务端第一步 | 浏览器 | 服务端第二步 |
| --- | --- | --- | --- |
| 注册 | `CreateRegistrationOptions(user, existing)`，保存挑战 | `navigator.credentials.create` | `VerifyRegistration(response, challenge)`，存下凭据 ID、公钥、签名计数与所属用户 |
| 认证 | `CreateAuthenticationOptions(allowed)`，保存挑战 | `navigator.credentials.get` | 按凭据 ID 找到存储的凭据，`VerifyAuthentication(response, challenge, stored, expectedUserHandle)`，更新签名计数 |

> 图：注册仪式：服务端生成选项并保存挑战，浏览器让认证器建出密钥对，服务端取回挑战核对响应，应用存下公钥与所属用户

> 图：认证仪式：认证器用私钥签一次性挑战，服务端按存储的公钥验签、核对凭据属于谁与签名计数，登录的用户取核对结果里的句柄

### 免用户名与第二因素

- **免用户名登录**：`allowed` 为空，浏览器列出本站的全部通行密钥让用户选；`expectedUserHandle` 传 `null`，响应必须带 `userHandle`。登录的用户取核对结果的 `UserHandle`（来自存储的凭据），不直接取响应里的句柄。
- **先填账号或作为第二因素**：`allowed` 放这个用户已有的凭据，把已认出的用户句柄传给 `expectedUserHandle`，凭据不属于他即拒绝。不传的话，知道口令的攻击者能用自己账号下的通行密钥完成别人的登录。

用户句柄用不含个人信息的标识（如用户 ID 的字节），1 到 64 字节。

## 快速开始

```bash
dotnet add package XiHan.Framework.Security.WebAuthn
```

```json
{
  "XiHan": {
    "Security": {
      "WebAuthn": {
        "RelyingPartyId": "localhost",
        "Origins": [ "http://localhost:5000" ]
      }
    }
  }
}
```

在 `AddXiHan` 里装配特性，容器里就有单例 `WebAuthnCeremonies`：

```csharp
using XiHan.Framework.Security.WebAuthn;

builder.AddXiHan(xihan => xihan.UseStandardProfile().UseFeature<WebAuthnSecurityFeature>());
```

下面的服务把两次仪式串起来。`IPasskeyStore`（凭据表）与 `IChallengeStore`（一次性挑战，取出即删）是应用自己的接口，常用缓存与数据库实现：

```csharp
using System.Buffers.Text;
using XiHan.Framework.Security.WebAuthn;

// 应用自己的凭据行：所属用户的句柄与凭据一起存
public sealed record Passkey(string CredentialId, string PublicKey, uint SignCount, string UserHandle, IReadOnlyList<string> Transports);

public sealed class PasskeyService(WebAuthnCeremonies ceremonies, IPasskeyStore store, IChallengeStore challenges)
{
    // 用户句柄用不含个人信息的字节（这里是用户 ID 的 GUID 字节）
    public static string HandleOf(Guid userId) => Base64Url.EncodeToString(userId.ToByteArray());

    public async Task<WebAuthnCreationOptions> BeginRegistrationAsync(Guid userId, string userName, string displayName, CancellationToken ct)
    {
        var handle = HandleOf(userId);
        var existing = await store.ListAsync(handle, ct);
        var options = ceremonies.CreateRegistrationOptions(
            new WebAuthnUserEntity(handle, userName, displayName),
            [.. existing.Select(static p => new WebAuthnCredentialDescriptor("public-key", p.CredentialId, p.Transports))]);
        await challenges.SaveAsync($"reg:{handle}", options.Challenge, ceremonies.Options.Timeout, ct);
        return options;
    }

    public async Task<bool> CompleteRegistrationAsync(Guid userId, WebAuthnRegistrationResponse response, CancellationToken ct)
    {
        var handle = HandleOf(userId);
        if (await challenges.TakeAsync($"reg:{handle}", ct) is not { } challenge)
        {
            return false;
        }

        var registered = ceremonies.VerifyRegistration(response, challenge);
        if (!registered.TryGetValue(out var credential))
        {
            // registered 的错误码与 reason 只进日志
            return false;
        }

        return await store.TryAddAsync(new Passkey(credential.CredentialId, credential.PublicKey, credential.SignCount, handle, credential.Transports), ct);
    }

    // 免用户名：allowCredentials 为空，挑战按会话保存
    public async Task<WebAuthnRequestOptions> BeginLoginAsync(string sessionId, CancellationToken ct)
    {
        var options = ceremonies.CreateAuthenticationOptions([]);
        await challenges.SaveAsync($"login:{sessionId}", options.Challenge, ceremonies.Options.Timeout, ct);
        return options;
    }

    // 返回登录用户的句柄；先认出用户的流程把他的句柄传给 expectedUserHandle
    public async Task<string?> CompleteLoginAsync(string sessionId, WebAuthnAuthenticationResponse response, string? expectedUserHandle, CancellationToken ct)
    {
        if (await challenges.TakeAsync($"login:{sessionId}", ct) is not { } challenge
            || await store.FindAsync(response.Id, ct) is not { } stored)
        {
            return null;
        }

        var verified = ceremonies.VerifyAuthentication(
            response,
            challenge,
            new WebAuthnStoredCredential(stored.CredentialId, stored.PublicKey, stored.SignCount, stored.UserHandle),
            expectedUserHandle);
        if (!verified.TryGetValue(out var assertion))
        {
            return null;
        }

        await store.UpdateSignCountAsync(stored.CredentialId, assertion.SignCount, ct);
        // 登录的用户取核对结果里的句柄（来自存储的凭据），不取响应里的
        return assertion.UserHandle;
    }
}
```

::: details IPasskeyStore 与 IChallengeStore 的形状
```csharp
public interface IPasskeyStore
{
    ValueTask<IReadOnlyList<Passkey>> ListAsync(string userHandle, CancellationToken cancellationToken);

    ValueTask<Passkey?> FindAsync(string credentialId, CancellationToken cancellationToken);

    // 凭据 ID 已存在时返回 false：同一 ID 不应属于两个用户
    ValueTask<bool> TryAddAsync(Passkey passkey, CancellationToken cancellationToken);

    ValueTask UpdateSignCountAsync(string credentialId, uint signCount, CancellationToken cancellationToken);
}

// 一次性、有时限的挑战：Take 取出即删
public interface IChallengeStore
{
    ValueTask SaveAsync(string key, string challenge, TimeSpan lifetime, CancellationToken cancellationToken);

    ValueTask<string?> TakeAsync(string key, CancellationToken cancellationToken);
}
```
:::

## 详细用法

### 浏览器侧

选项按 camelCase 序列化后直接交给浏览器，响应用 `toJSON()` 交回，不需要手写 base64url 转换：

```javascript
const options = PublicKeyCredential.parseRequestOptionsFromJSON(await (await fetch("/api/passkeys:login-options", { method: "POST" })).json());
const credential = await navigator.credentials.get({ publicKey: options });
await fetch("/api/passkeys:login", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(credential.toJSON()) });
```

注册时换成 `parseCreationOptionsFromJSON` 与 `navigator.credentials.create`。前端开发服务器与后端端口不同时，`Origins` 写浏览器地址栏里的那个来源。

### 配置

配置节 `XiHan:Security:WebAuthn`，装配时读一次，缺少必填项或值不合法即启动失败：

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `RelyingPartyId` | `string` | 必填 | 可注册的域名（如 `example.com`、本地开发的 `localhost`），不带协议、端口与路径 |
| `RelyingPartyName` | `string` | 同 `RelyingPartyId` | 认证器上显示的名称 |
| `Origins` | `string[]` | 必填 | 允许的来源 `scheme://host[:port]`；主机等于 RP ID 或是它的子域，`https` 之外只允许 `localhost` 的 `http` |
| `UserVerification` | `Required` / `Preferred` / `Discouraged` | `Required` | 为 `Required` 时核对响应带 UV 标志 |
| `ResidentKey` | `Required` / `Preferred` / `Discouraged` | `Required` | 是否要求可发现凭据 |
| `TimeoutSeconds` | `int` | 300 | 仪式的超时，写进选项交给浏览器 |
| `ChallengeSize` | `int` | 32 | 挑战的字节数，16 到 64 |

挑战是一次性的秘密：存进有时限的缓存，第二步取出即删，过期或取不到就让用户重来。时限不短于 `TimeoutSeconds`（`ceremonies.Options.Timeout`）。

### 失败与原因

核对按 RFC-0008「WebAuthn」的顺序进行，第一处不符即返回 `Result` 的失败，不抛出，错误参数 `reason` 说明是哪一处（逐条见 [Security.WebAuthn](/packages/security-webauthn#核对顺序)）：

| 错误码 | 含义 | 常见原因 |
| --- | --- | --- |
| `SECURITY_VALIDATION_006` | 响应解析不了 | 前端改动了响应，或把 `rawId` 当作二进制再编码了一遍 |
| `SECURITY_VALIDATION_007` | 公钥算法不支持 | 认证器只给了 EdDSA；选项里列出的算法它都不支持时，浏览器本该拒绝 |
| `SECURITY_DENIED_005` | 核对不通过 | `challenge`：挑战过期后重放或串了会话；`origin`：来源没配进 `Origins`；`rp_id`：域名与 RP ID 不配套；`user_verified`：认证器没做本机验证；`user_handle`：凭据不属于期望的用户；`signature`：响应被篡改 |
| `SECURITY_DENIED_006` | 签名计数没有增加 | 认证器可能被复制：提醒本人，必要时停用这把凭据 |

对外给用户的提示不必区分这些原因；日志里记下错误码与 `reason` 便于排查。这些码成为调用结果时的 HTTP 状态见 [Security.Abstractions](/packages/security-abstractions#错误码)。

### 测试

[Testing](/packages/testing) 的 `WebAuthnTestAuthenticator` 在内存里持有一把私钥，按真实格式生成注册与认证响应；`WebAuthnTestCeremony` 的每一项都能单独篡改（挑战、来源、RP ID、标志位、签名、用户句柄），用来覆盖每种失败：

```csharp
using Microsoft.Extensions.Configuration;
using XiHan.Framework.Security.WebAuthn;
using XiHan.Framework.Testing;

var ceremonies = new WebAuthnCeremonies(WebAuthnOptions.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
{
    ["XiHan:Security:WebAuthn:RelyingPartyId"] = "example.com",
    ["XiHan:Security:WebAuthn:Origins:0"] = "https://example.com",
}).Build()));
var user = new WebAuthnUserEntity(PasskeyService.HandleOf(Guid.NewGuid()), "alice", "Alice");
using var authenticator = new WebAuthnTestAuthenticator();

var creation = ceremonies.CreateRegistrationOptions(user, []);
var registration = authenticator.Register(new WebAuthnTestCeremony { Challenge = creation.Challenge, Origin = "https://example.com", RelyingPartyId = "example.com", UserHandle = user.Id });
var registered = ceremonies.VerifyRegistration(registration, creation.Challenge).ValueOrThrow();

var request = ceremonies.CreateAuthenticationOptions([]);
var assertion = authenticator.Authenticate(new WebAuthnTestCeremony { Challenge = request.Challenge, Origin = "https://example.com", RelyingPartyId = "example.com", UserHandle = user.Id });
var stored = new WebAuthnStoredCredential(registered.CredentialId, registered.PublicKey, registered.SignCount, user.Id);
var verified = ceremonies.VerifyAuthentication(assertion, request.Challenge, stored, expectedUserHandle: null).ValueOrThrow();

// 篡改来源：核对失败，reason 为 origin
var forged = authenticator.Authenticate(new WebAuthnTestCeremony { Challenge = request.Challenge, Origin = "https://evil.example", RelyingPartyId = "example.com", UserHandle = user.Id });
var rejected = ceremonies.VerifyAuthentication(forged, request.Challenge, stored with { SignCount = verified.SignCount }, null);
```

## 进阶与大型项目

- **挑战存储**：多实例部署时挑战要放在共享的缓存里（取选项与交回响应可能落到不同实例），取出即删，过期时间不短于 `TimeoutSeconds`。
- **凭据管理**：一个用户可以有多把通行密钥（手机、电脑、安全密钥），给每把起名、记最后使用时间，允许用户停用；注册时把已有凭据放进 `excludeCredentials`，避免同一个认证器重复注册。
- **当作二次验证**：敏感操作要求 `StepUpMaxAge` 时（见[二次验证](/security/authorization#二次验证)），用一次通行密钥认证仪式重新验证本人，通过后签发带新 `auth_time` 的令牌。
- **签名计数回退**：`SECURITY_DENIED_006` 不一定是攻击，但不要静默放过：记安全事件、通知本人，必要时停用该凭据。
- **域名规划**：`RelyingPartyId` 决定凭据能在哪些子域使用，上线后再改会让已注册的凭据全部失效，取最稳定的那一级域名。
- **账号恢复**：设备全部丢失的用户要有恢复途径（另一把通行密钥、恢复码、人工核验），不要让通行密钥成为唯一的门。

## 扩展与二次开发

- `WebAuthnCeremonies` 不定义凭据存储，凭据的形状、租户与启停完全由应用决定；它的输入输出（`WebAuthnStoredCredential`、`WebAuthnRegisteredCredential`、`WebAuthnVerifiedAssertion`）都是普通记录，方便映射到自己的表。
- 证明一律请求 `none`，证明声明不校验；需要按认证器型号做白名单时，本包不够用，要请求 `direct` 或 `enterprise` 证明并自己核对信任链与元数据服务，见 [Security.WebAuthn](/packages/security-webauthn)。
- 自己实现 `security.webauthn@1` 时，按规范的一致性向量 `conformance/vectors/security/webauthn.json` 逐条回放。

## 常见问题

### 本地开发报 `origin`

`Origins` 必须与浏览器地址栏里的来源完全一致（协议、主机、端口）。`http` 只允许 `localhost`；用局域网 IP 访问时浏览器本身就不允许通行密钥，改用 `localhost` 或配 HTTPS 域名。

### 换了域名，用户的通行密钥都不能用了

凭据绑定在 `RelyingPartyId` 上。新域名是原 RP ID 的子域时，保持 `RelyingPartyId` 不变、把新来源加进 `Origins` 即可；完全不同的域名只能让用户重新注册。

### 免用户名登录拿到的用户是谁

取 `VerifyAuthentication` 结果的 `UserHandle`，它来自存储的凭据；不要取响应里的 `userHandle`，也不要信任前端传来的用户 ID。

### 同步的通行密钥签名计数总是 0

多数同步的通行密钥不计数，新旧都是 0 时放行；只要有一个不为 0，新值就必须大于旧值。

## 延伸阅读

- 包参考：[Security.WebAuthn](/packages/security-webauthn)、[Testing](/packages/testing)
- 相关章节：[认证](/security/authentication)、[授权与权限](/security/authorization)
- 规范：RFC-0008《认证与授权》「WebAuthn」
- 外部：[Web Authentication API（MDN）](https://developer.mozilla.org/zh-CN/docs/Web/API/Web_Authentication_API)、[RFC 8152 COSE](https://www.rfc-editor.org/rfc/rfc8152)、[RFC 8949 CBOR](https://www.rfc-editor.org/rfc/rfc8949)
- 下一步：[IP 归属地](/security/ip-region)
