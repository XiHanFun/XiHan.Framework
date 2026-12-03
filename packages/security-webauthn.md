来源：https://framework.docs.xihanfun.com/packages/security-webauthn

# XiHan.Framework.Security.WebAuthn

通行密钥（WebAuthn）的依赖方实现：生成注册与认证仪式的选项，按规范的顺序核对浏览器交回的响应，提供 `security.webauthn@1`。适用于要做免密码、免用户名登录，或把通行密钥当作第二因素的应用。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Security.WebAuthn` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `security.webauthn@1`；依赖 `kernel.hosting@1` |
| 特性入口 | `WebAuthnSecurityFeature`（清单 `xihan.security.webauthn`，`role: provider`） |
| 配置节 | `XiHan:Security:WebAuthn` |
| 依赖 | `XiHan.Framework.Security.Abstractions`、`System.Formats.Cbor`；公开面不暴露第三方类型 |
| AOT | 兼容 |
| 稳定性 | Preview |

## 概念

`WebAuthnSecurityFeature` 登记单例 `WebAuthnCeremonies`。它是无状态的，只做协议层的事：生成选项、解析 CBOR 编码的认证器数据与 COSE 公钥、核对客户端数据、验签、看签名计数。协议本身见 [MDN 的 Web Authentication API](https://developer.mozilla.org/zh-CN/docs/Web/API/Web_Authentication_API)，两次仪式的时序与应用要做的事见[通行密钥](/security/webauthn)。

- 挑战由应用保存到仪式结束（一次性、有时限），凭据由应用存储；框架不定义凭据存储，凭据的归属、命名、启停与租户是应用的业务。
- 选项与响应和 WebAuthn Level 3 的 JSON 同形，二进制一律 base64url（无填充）；浏览器侧用 `PublicKeyCredential.parseCreationOptionsFromJSON` / `parseRequestOptionsFromJSON` 还原选项，用 `credential.toJSON()` 交回响应。
- 证明一律请求 `none`，证明声明不校验：公钥是否真由认证器持有，由之后每次认证的签名证明。
- 算法依次是 ES256（P-256）、PS256、RS256；EdDSA 不支持。

怎么用：

- 登录页「用通行密钥登录」，免用户名、免密码：用户验证与可发现凭据都按缺省的 `Required`，认证时 `allowCredentials` 为空。
- 只把通行密钥当第二因素：`ResidentKey` 设为 `Discouraged`，认证时把用户已有的凭据放进 `allowCredentials`，并把已认出的用户句柄传给 `expectedUserHandle`。
- 需要证明信任链或元数据服务（只允许特定型号的安全密钥）：本包不做。`WebAuthnRegisteredCredential.Aaguid` 在 `none` 证明下是认证器自报的型号，没有经过证明，不能拿来做型号白名单。

## 快速开始

```bash
dotnet add package XiHan.Framework.Security.WebAuthn
```

```csharp
using XiHan.Framework.Security.WebAuthn;

builder.AddXiHan(xihan => xihan.UseStandardProfile().UseFeature<WebAuthnSecurityFeature>());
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

容器里就有单例 `WebAuthnCeremonies`。不开浏览器也能把两次仪式走一遍：[Testing](/packages/testing) 的 `WebAuthnTestAuthenticator` 在内存里持有一把私钥，按真实格式生成响应：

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
```

`PasskeyService.HandleOf` 与完整的注册、登录服务（挑战存储、凭据表、签名计数更新）见[通行密钥](/security/webauthn#快速开始)。

## 配置

| 键（`XiHan:Security:WebAuthn`） | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `RelyingPartyId` | `string` | 必填 | 可注册的域名（如 `example.com`、本地开发的 `localhost`），不带协议、端口与路径；保存为小写 |
| `RelyingPartyName` | `string` | 同 `RelyingPartyId` | 认证器上显示的名称 |
| `Origins` | `string[]` | 必填 | 允许的来源，形如 `scheme://host[:port]`、不带路径；主机必须等于 RP ID 或是它的子域，`https` 之外只允许 `localhost` 的 `http` |
| `UserVerification` | `Required` / `Preferred` / `Discouraged` | `Required` | 为 `Required` 时核对响应带 UV 标志；取枚举名，不收数字 |
| `ResidentKey` | `Required` / `Preferred` / `Discouraged` | `Required` | 是否要求可发现凭据 |
| `TimeoutSeconds` | `int` | 300 | 仪式的超时，正整数，写进选项交给浏览器 |
| `ChallengeSize` | `int` | 32 | 挑战的字节数，16 到 64 |

```json
{
  "XiHan": {
    "Security": {
      "WebAuthn": {
        "RelyingPartyId": "example.com",
        "RelyingPartyName": "Example",
        "Origins": [ "https://example.com", "https://admin.example.com" ]
      }
    }
  }
}
```

配置在装配时读一次，缺少必填项、值不合法或来源与 RP ID 不配套即启动失败（`ArgumentException`）。前端开发服务器与后端端口不同时，来源写浏览器地址栏里的那个（如 `http://localhost:9100`）。

## 详细用法

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `WebAuthnSecurityFeature` | 特性入口 |
| `WebAuthnOptions` | 上表的配置（超时为 `TimeSpan Timeout`）；`FromConfiguration` 读取并核对 |
| `WebAuthnCeremonies` | `Options`、`CreateRegistrationOptions(user, excludeCredentials)`、`CreateAuthenticationOptions(allowCredentials)`、`VerifyRegistration(response, expectedChallenge)`、`VerifyAuthentication(response, expectedChallenge, credential, expectedUserHandle)` |
| `WebAuthnUserEntity`、`WebAuthnCredentialDescriptor` | 注册的用户（句柄是 1 到 64 字节的 base64url）与凭据描述 |
| `WebAuthnCreationOptions` / `WebAuthnRequestOptions` | 交给浏览器的选项，`Challenge` 由应用保存 |
| `WebAuthnRegistrationResponse` / `WebAuthnAuthenticationResponse` | 浏览器交回的响应（`PublicKeyCredential` 的 JSON 形态），认证器的部分是 `WebAuthnAttestationResponse` / `WebAuthnAssertionResponse`；`transports` 与 `userHandle` 可以省略 |
| `WebAuthnRegisteredCredential` | 注册核对通过的凭据：凭据 ID、COSE 公钥、算法、签名计数、AAGUID、UV / BE / BS、传输方式、证明格式 |
| `WebAuthnStoredCredential` | 应用存储的凭据（凭据 ID、公钥、签名计数、所属用户的句柄），认证时交给核对 |
| `WebAuthnVerifiedAssertion` | 认证核对通过的结果：凭据 ID、新的签名计数、UV、BS、所属用户的句柄 `UserHandle` |

### 核对顺序

核对按 RFC-0008「WebAuthn」的顺序进行，第一处不符即返回 `Result` 的失败，不抛出；错误参数 `reason` 说明是哪一处：

> 图：核对按固定顺序进行，第一处不符即返回带 reason 的失败；凭据属于谁与签名计数都放在验签之后，没有私钥的人试探不出它们

| `reason` | 错误码 | 含义 |
| --- | --- | --- |
| `id` | `SECURITY_VALIDATION_006` | 凭据类型不是 `public-key`，或 `id` 与 `rawId` 不同、解不开 |
| `client_data` | `SECURITY_VALIDATION_006` | 客户端数据不是 JSON 对象或缺字段 |
| `type` | `SECURITY_DENIED_005` | 客户端数据的仪式类型不符 |
| `challenge` | `SECURITY_DENIED_005` | 挑战不符（定长比较） |
| `origin` | `SECURITY_DENIED_005` | 来源不在 `Origins` 里 |
| `cross_origin` | `SECURITY_DENIED_005` | 在跨源的 iframe 里发起 |
| `attestation_object` | `SECURITY_VALIDATION_006` | 证明对象不是合法的 CBOR 映射或缺字段 |
| `authenticator_data` | `SECURITY_VALIDATION_006` | 认证器数据的长度或结构不合法 |
| `rp_id` | `SECURITY_DENIED_005` | RP ID 哈希不符 |
| `user_present` | `SECURITY_DENIED_005` | 用户不在场 |
| `user_verified` | `SECURITY_DENIED_005` | 要求用户验证而没有做 |
| `flags` | `SECURITY_VALIDATION_006` | 标志位自相矛盾：不可备份却已备份 |
| `attested_credential` | `SECURITY_VALIDATION_006` | 注册响应没有证明凭据数据 |
| `credential_id` | `SECURITY_VALIDATION_006` | 凭据 ID 的长度不合法或与 `rawId` 不同 |
| `public_key` | `SECURITY_VALIDATION_006` | 公钥不是合法的 COSE 键，或 RSA 模长不在 2048 到 4096 位之间 |
| `attestation` | `SECURITY_VALIDATION_006` | `none` 证明的声明不为空 |
| `credential` | `SECURITY_DENIED_005` | 响应的凭据不是存储的那个 |
| `signature` | `SECURITY_DENIED_005` | 签名不符 |
| `user_handle` | `SECURITY_DENIED_005` | 凭据不属于期望的用户、响应的句柄与所属用户不同，或免用户名时响应没带句柄 |

公钥算法不支持是 `SECURITY_VALIDATION_007`（参数 `algorithm`，COSE 算法编号）；签名计数没有增加是 `SECURITY_DENIED_006`（参数 `stored`、`received`）。这些码成为调用结果时的 HTTP 状态见 [Security.Abstractions](/packages/security-abstractions#错误码)。

### 行为与限制

- **签名计数**：新旧值有一个不为 0 时新值必须大于旧值，否则 `SECURITY_DENIED_006`。它是认证器可能被复制的信号，应用应提醒本人或停用这把凭据；都为 0 的认证器（多数同步的通行密钥）不计数，放行。计数在验签之后判定，签名不对的响应不会泄露存储的计数。
- **凭据属于谁**：存储的凭据必须记下所属用户的句柄；传了 `expectedUserHandle` 时凭据必须属于他，没传时响应必须带 `userHandle`；响应带了句柄就必须等于所属用户。它在验签之后判定：签名不对的响应只得到 `signature`，没有私钥的人试不出凭据属于谁。
- **挑战与来源**：挑战定长比较；客户端数据的哈希在签名里，挑战与来源受签名保护。
- **不读的部分**：客户端扩展结果不读；证明声明不校验（`none` 证明的声明必须为空）。
- **调用方错误**：应用给的期望挑战、存储的凭据 ID、存储的用户句柄或 `expectedUserHandle` 不是 base64url 时抛 `ArgumentException`；用户句柄不是 1 到 64 字节或账号名为空时，生成注册选项抛 `ArgumentException`。

## 进阶与大型项目

- **挑战放共享缓存**：多实例部署时取选项与交回响应可能落在不同实例，挑战存进共享缓存，取出即删，时限不短于 `ceremonies.Options.Timeout`。
- **凭据表**：凭据 ID 全局唯一（同一 ID 不应属于两个用户，注册时已存在就拒绝），记下所属用户的句柄、公钥、签名计数、传输方式、名称与最后使用时间；更新签名计数用条件更新，避免并发认证把计数写回旧值。
- **RP ID 规划**：`RelyingPartyId` 决定凭据在哪些子域可用，上线后改它会让已注册的凭据全部失效，选最稳定的那一级域名；新增的子域只需加进 `Origins`。
- **当作二次验证**：要求 `StepUpMaxAge` 的操作，用一次认证仪式重新验证本人，通过后签发带新 `auth_time` 的令牌，见[二次验证](/security/authorization#二次验证)。
- **监控**：对 `SECURITY_DENIED_006` 与 `user_handle` 失败记安全事件，它们是凭据被复制或被冒用的信号。

## 扩展与二次开发

- 存储完全由应用决定：`WebAuthnStoredCredential` 等都是普通记录，映射到自己的表即可，常见的写法见[通行密钥](/security/webauthn#快速开始)的 `IPasskeyStore` / `IChallengeStore`。
- 型号白名单、企业证明：本包只请求 `none` 证明。需要时自己请求 `direct` 或 `enterprise` 证明，核对证明声明的信任链与元数据服务，再把公钥交给本包做之后的认证核对。
- 自己实现 `security.webauthn@1`：按规范的一致性向量 `conformance/vectors/security/webauthn.json` 逐条回放，核对顺序与每条的 `reason` 都要一致。

## 常见问题

### 报 `origin`，配置看着没错

`Origins` 必须与浏览器地址栏里的来源完全一致（协议、主机、端口），且主机是 RP ID 或它的子域。经反向代理时写用户看到的那个地址，不是后端的内网地址。

### 报 `user_verified`

`UserVerification` 是 `Required`，而认证器没有做本机验证（指纹、面容、PIN）。浏览器的选项里同样要求了 UV，多半是认证器不支持；可以改为 `Preferred`，代价是不能确认是本人在操作。

### 报 `SECURITY_VALIDATION_007`

认证器只给了本包不支持的算法（如 EdDSA）。选项里只列出 ES256、PS256、RS256，正常的浏览器与认证器会选其中之一。

### 同一个认证器注册了两次

注册时把用户已有的凭据放进 `CreateRegistrationOptions` 的 `excludeCredentials`，浏览器会拒绝重复注册；服务端存凭据时也按凭据 ID 去重。

## 延伸阅读

- 指南：[通行密钥](/security/webauthn)、[认证](/security/authentication)、[授权与权限](/security/authorization)
- 包参考：[Security.Abstractions](/packages/security-abstractions)、[Testing](/packages/testing)
- 规范：RFC-0008《认证与授权》「WebAuthn」；一致性向量 `conformance/vectors/security/webauthn.json`
- 外部：[Web Authentication API（MDN）](https://developer.mozilla.org/zh-CN/docs/Web/API/Web_Authentication_API)、[RFC 8152 COSE](https://www.rfc-editor.org/rfc/rfc8152)、[RFC 8949 CBOR](https://www.rfc-editor.org/rfc/rfc8949)
