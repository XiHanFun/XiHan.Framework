// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Security.WebAuthn;

/// <summary>
/// 通行密钥注册与认证仪式的选项生成与响应校验
/// </summary>
/// <remarks>
/// 无状态、线程安全：挑战由应用保存到仪式结束（一次性、有时限），凭据由应用存储。核对顺序与失败的 <c>reason</c> 见 RFC-0008「WebAuthn」，第一处不符即返回
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class WebAuthnCeremonies
{
    /// <summary>
    /// 凭据类型
    /// </summary>
    private const string PublicKeyType = "public-key";

    /// <summary>
    /// 注册仪式的客户端数据类型
    /// </summary>
    private const string CreateCeremonyType = "webauthn.create";

    /// <summary>
    /// 认证仪式的客户端数据类型
    /// </summary>
    private const string GetCeremonyType = "webauthn.get";

    /// <summary>
    /// 证明格式 none
    /// </summary>
    private const string NoneAttestation = "none";

    /// <summary>
    /// 用户句柄的最大字节数
    /// </summary>
    private const int MaximumUserHandleLength = 64;

    /// <summary>
    /// 凭据 ID 的最大字节数
    /// </summary>
    private const int MaximumCredentialIdLength = 1023;

    /// <summary>
    /// 接受的算法，按偏好排序
    /// </summary>
    private static readonly WebAuthnCredentialParameter[] _parameters =
    [
        new(PublicKeyType, CoseKey.Es256),
        new(PublicKeyType, CoseKey.Ps256),
        new(PublicKeyType, CoseKey.Rs256),
    ];

    /// <summary>
    /// RP ID 的 SHA-256
    /// </summary>
    private readonly byte[] _rpIdHash;

    /// <summary>
    /// 以选项构造
    /// </summary>
    /// <param name="options">依赖方选项</param>
    /// <exception cref="ArgumentException">某个来源的主机既不是 RP ID 也不是它的子域</exception>
    public WebAuthnCeremonies(WebAuthnOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        WebAuthnOptions.Validate(options);
        Options = options;
        _rpIdHash = SHA256.HashData(Encoding.UTF8.GetBytes(options.RelyingPartyId));
    }

    /// <summary>
    /// 依赖方选项
    /// </summary>
    public WebAuthnOptions Options { get; }

    /// <summary>
    /// 生成注册仪式的选项
    /// </summary>
    /// <param name="user">要注册凭据的用户</param>
    /// <param name="excludeCredentials">该用户已有的凭据</param>
    /// <returns>选项；应用保存其中的挑战</returns>
    /// <exception cref="ArgumentException">用户句柄不是 1 到 64 字节的 base64url，或账号名为空</exception>
    public WebAuthnCreationOptions CreateRegistrationOptions(WebAuthnUserEntity user, IReadOnlyList<WebAuthnCredentialDescriptor> excludeCredentials)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(excludeCredentials);
        if (!Base64UrlText.TryDecode(user.Id, out var handle) || handle.Length > MaximumUserHandleLength)
        {
            throw new ArgumentException("The user handle must be 1 to 64 bytes encoded as base64url.", nameof(user));
        }

        if (string.IsNullOrWhiteSpace(user.Name))
        {
            throw new ArgumentException("The user name must not be empty.", nameof(user));
        }

        var residentKey = Options.ResidentKey;
        return new WebAuthnCreationOptions(
            new WebAuthnRelyingParty(Options.RelyingPartyId, Options.RelyingPartyName ?? Options.RelyingPartyId),
            user,
            NewChallenge(),
            _parameters,
            TimeoutMilliseconds(),
            excludeCredentials,
            new WebAuthnAuthenticatorSelection(ToJson(residentKey), residentKey == WebAuthnRequirement.Required, ToJson(Options.UserVerification)),
            NoneAttestation);
    }

    /// <summary>
    /// 生成认证仪式的选项
    /// </summary>
    /// <param name="allowCredentials">可用的凭据；为空即请求可发现凭据（免用户名登录）</param>
    /// <returns>选项；应用保存其中的挑战</returns>
    public WebAuthnRequestOptions CreateAuthenticationOptions(IReadOnlyList<WebAuthnCredentialDescriptor> allowCredentials)
    {
        ArgumentNullException.ThrowIfNull(allowCredentials);
        return new WebAuthnRequestOptions(NewChallenge(), TimeoutMilliseconds(), Options.RelyingPartyId, allowCredentials, ToJson(Options.UserVerification));
    }

    /// <summary>
    /// 核对注册响应
    /// </summary>
    /// <param name="response">浏览器交回的响应</param>
    /// <param name="expectedChallenge">本次仪式保存的挑战（base64url）</param>
    /// <returns>核对通过的凭据；解析不了为 <c>SECURITY_VALIDATION_006</c>，算法不支持为 <c>SECURITY_VALIDATION_007</c>，核对不通过为 <c>SECURITY_DENIED_005</c></returns>
    /// <exception cref="ArgumentException"><paramref name="expectedChallenge"/> 不是 base64url</exception>
    public Result<WebAuthnRegisteredCredential> VerifyRegistration(WebAuthnRegistrationResponse response, string expectedChallenge)
    {
        ArgumentNullException.ThrowIfNull(response);
        var challenge = DecodeChallenge(expectedChallenge);
        // 第一步：凭据类型与 ID 要合法，并带有响应正文
        if (!TryReadId(response.Type, response.Id, response.RawId, out var rawId) || response.Response is not { } attestationResponse)
        {
            return WebAuthnFailures.Malformed(WebAuthnReasons.Id);
        }

        // 第二步：解出客户端数据，再核对类型、挑战与来源
        if (!Base64UrlText.TryDecode(attestationResponse.ClientDataJson, out var clientDataJson) || !ClientData.TryParse(clientDataJson, out var clientData) || clientData is null)
        {
            return WebAuthnFailures.Malformed(WebAuthnReasons.ClientData);
        }

        // 客户端数据解得出，但不是这次仪式的
        if (CheckClientData(clientData, CreateCeremonyType, challenge) is { } clientFailure)
        {
            return clientFailure;
        }

        // 第三步：解出证明对象与里面的认证器数据
        if (!Base64UrlText.TryDecode(attestationResponse.AttestationObject, out var encoded) || !AttestationObject.TryParse(encoded, out var attestation) || attestation is null)
        {
            return WebAuthnFailures.Malformed(WebAuthnReasons.AttestationObject);
        }

        // 证明对象里的认证器数据结构不对
        if (!AuthenticatorData.TryParse(attestation.AuthenticatorData, out var authenticatorData) || authenticatorData is null)
        {
            return WebAuthnFailures.Malformed(WebAuthnReasons.AuthenticatorData);
        }

        // 第四步：核对 RP ID、用户在场与验证、备份标志
        if (CheckAuthenticatorData(authenticatorData) is { } dataFailure)
        {
            return dataFailure;
        }

        // 第五步：注册必须带上新凭据的 ID 与公钥
        if (!authenticatorData.HasAttestedCredential || authenticatorData.CredentialId is not { } credentialId || authenticatorData.CredentialPublicKey is not { } publicKey)
        {
            return WebAuthnFailures.Malformed(WebAuthnReasons.AttestedCredential);
        }

        // 凭据 ID 超长，或与响应外层写的 ID 不一致
        if (credentialId.Length > MaximumCredentialIdLength || credentialId.Length == 0 || !credentialId.AsSpan().SequenceEqual(rawId))
        {
            return WebAuthnFailures.Malformed(WebAuthnReasons.CredentialId);
        }

        // 第六步：公钥要能读出，且是支持的算法
        var key = CoseKey.Read(publicKey);
        // 公钥结构不合法或算法不支持，错误里已经区分
        if (!key.TryGetValue(out var coseKey))
        {
            return key.Error!;
        }

        // 证明声明不校验（依赖方不要求证明）；none 格式按规范必须是空映射
        if (string.Equals(attestation.Format, NoneAttestation, StringComparison.Ordinal) && !attestation.StatementEmpty)
        {
            return WebAuthnFailures.Malformed(WebAuthnReasons.Attestation);
        }

        // 传输方式只是提示：去掉空白与重复，没报告就留空
        var transports = attestationResponse.Transports is { } reported
            ? [.. reported.Where(static t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.Ordinal)]
            : Array.Empty<string>();
        return new WebAuthnRegisteredCredential(
            Base64Url.EncodeToString(credentialId),
            Base64Url.EncodeToString(publicKey),
            coseKey.Algorithm,
            authenticatorData.SignCount,
            authenticatorData.Aaguid,
            authenticatorData.UserVerified,
            authenticatorData.BackupEligible,
            authenticatorData.BackedUp,
            transports,
            attestation.Format);
    }

    /// <summary>
    /// 核对认证响应
    /// </summary>
    /// <param name="response">浏览器交回的响应</param>
    /// <param name="expectedChallenge">本次仪式保存的挑战（base64url）</param>
    /// <param name="credential">按响应的凭据 ID 找到的存储凭据</param>
    /// <param name="expectedUserHandle">
    /// 登录前已经认出的用户（base64url）：先填账号、或作为第二因素的流程传这个用户，凭据必须属于他；
    /// 免用户名（可发现凭据）的流程传 <see langword="null"/>，此时响应必须带 <c>userHandle</c>，登录的用户取结果的 <see cref="WebAuthnVerifiedAssertion.UserHandle"/>（ADR-0179）
    /// </param>
    /// <returns>核对通过的结果；解析不了为 <c>SECURITY_VALIDATION_006</c>，核对不通过为 <c>SECURITY_DENIED_005</c>，签名计数没有增加为 <c>SECURITY_DENIED_006</c></returns>
    /// <exception cref="ArgumentException"><paramref name="expectedChallenge"/>、存储的凭据 ID、存储的用户句柄或 <paramref name="expectedUserHandle"/> 不是 base64url</exception>
    public Result<WebAuthnVerifiedAssertion> VerifyAuthentication(WebAuthnAuthenticationResponse response, string expectedChallenge, WebAuthnStoredCredential credential, string? expectedUserHandle)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(credential);
        // 先解应用自己传入的值：这里出错是应用存错或传错了，抛异常而不是返回失败
        var challenge = DecodeChallenge(expectedChallenge);
        if (!Base64UrlText.TryDecode(credential.CredentialId, out var storedId))
        {
            throw new ArgumentException("The stored credential ID must be base64url.", nameof(credential));
        }

        if (string.IsNullOrEmpty(credential.UserHandle) || !Base64UrlText.TryDecode(credential.UserHandle, out var ownerHandle))
        {
            throw new ArgumentException("The stored credential must record its owner's user handle as base64url.", nameof(credential));
        }

        byte[]? expectedOwner = null;
        if (expectedUserHandle is not null && !Base64UrlText.TryDecode(expectedUserHandle, out expectedOwner))
        {
            throw new ArgumentException("The expected user handle must be base64url.", nameof(expectedUserHandle));
        }

        // 第一步：凭据类型与 ID 要合法，并带有响应正文
        if (!TryReadId(response.Type, response.Id, response.RawId, out var rawId) || response.Response is not { } assertionResponse)
        {
            return WebAuthnFailures.Malformed(WebAuthnReasons.Id);
        }

        // 响应用的不是应用找出来的这一把凭据
        if (!rawId.AsSpan().SequenceEqual(storedId))
        {
            return WebAuthnFailures.Denied(WebAuthnReasons.Credential);
        }

        // 第二步：解出客户端数据，再核对类型、挑战与来源
        if (!Base64UrlText.TryDecode(assertionResponse.ClientDataJson, out var clientDataJson) || !ClientData.TryParse(clientDataJson, out var clientData) || clientData is null)
        {
            return WebAuthnFailures.Malformed(WebAuthnReasons.ClientData);
        }

        // 客户端数据解得出，但不是这次仪式的
        if (CheckClientData(clientData, GetCeremonyType, challenge) is { } clientFailure)
        {
            return clientFailure;
        }

        // 第三步：解出认证器数据，再核对 RP ID、用户在场与验证、备份标志
        if (!Base64UrlText.TryDecode(assertionResponse.AuthenticatorData, out var authenticatorBytes) || !AuthenticatorData.TryParse(authenticatorBytes, out var authenticatorData) || authenticatorData is null)
        {
            return WebAuthnFailures.Malformed(WebAuthnReasons.AuthenticatorData);
        }

        // 认证器数据解得出，但有一项核对不通过
        if (CheckAuthenticatorData(authenticatorData) is { } dataFailure)
        {
            return dataFailure;
        }

        // 第四步：用存储的公钥验签
        if (!Base64UrlText.TryDecode(credential.PublicKey, out var publicKey))
        {
            return WebAuthnFailures.Malformed(WebAuthnReasons.PublicKey);
        }

        var key = CoseKey.Read(publicKey);
        // 存储的公钥读不出，或算法不支持
        if (!key.TryGetValue(out var coseKey))
        {
            return key.Error!;
        }

        // 签名覆盖认证器数据与客户端数据的哈希：客户端数据里的挑战与来源由此受签名保护
        var signed = new byte[authenticatorBytes.Length + SHA256.HashSizeInBytes];
        authenticatorBytes.CopyTo(signed, 0);
        SHA256.HashData(clientDataJson, signed.AsSpan(authenticatorBytes.Length));
        if (!Base64UrlText.TryDecode(assertionResponse.Signature, out var signature) || !coseKey.Verify(signed, signature))
        {
            return WebAuthnFailures.Denied(WebAuthnReasons.Signature);
        }

        // 凭据属于谁（WebAuthn §7.2 第 6 步）：登录前已认出用户时，凭据必须属于他，否则攻击者能用自己账号下的凭据签受害者的挑战；
        // 没有认出用户（免用户名）时响应必须带句柄。响应带了句柄就必须等于存储的所属用户，防止拿别人的句柄冒充（ADR-0179）
        // 放在验签之后：签名不对的响应只得到 signature，没有私钥的人试不出凭据属于谁（ADR-0216）
        if (expectedOwner is not null && !expectedOwner.AsSpan().SequenceEqual(ownerHandle))
        {
            return WebAuthnFailures.Denied(WebAuthnReasons.UserHandle);
        }

        // 响应带了句柄：必须就是凭据的所属用户
        if (assertionResponse.UserHandle is { Length: > 0 } receivedHandle)
        {
            // 句柄解不出，或是别的用户
            if (!Base64UrlText.TryDecode(receivedHandle, out var actualHandle) || !actualHandle.AsSpan().SequenceEqual(ownerHandle))
            {
                return WebAuthnFailures.Denied(WebAuthnReasons.UserHandle);
            }
        }
        else if (expectedOwner is null)
        {
            // 既没有预先认出用户，响应也没带句柄：不知道是谁在登录
            return WebAuthnFailures.Denied(WebAuthnReasons.UserHandle);
        }

        // 计数在签名之后判定：签名不对的响应不该泄露存储的计数；都为 0 是不计数的认证器
        var received = authenticatorData.SignCount;
        if ((credential.SignCount != 0 || received != 0) && received <= credential.SignCount)
        {
            return WebAuthnFailures.CounterRegressed(credential.SignCount, received);
        }

        return new WebAuthnVerifiedAssertion(Base64Url.EncodeToString(rawId), received, authenticatorData.UserVerified, authenticatorData.BackedUp, Base64Url.EncodeToString(ownerHandle));
    }

    /// <summary>
    /// 要求程度在 JSON 里的写法
    /// </summary>
    /// <param name="requirement">要求程度</param>
    /// <returns>小写的名字</returns>
    private static string ToJson(WebAuthnRequirement requirement) => requirement switch
    {
        WebAuthnRequirement.Preferred => "preferred",
        WebAuthnRequirement.Discouraged => "discouraged",
        // 其余都按必须处理，取最严的一档
        _ => "required",
    };

    /// <summary>
    /// 核对凭据类型并解出 rawId
    /// </summary>
    /// <param name="type">凭据类型，只认 <c>public-key</c></param>
    /// <param name="id">凭据 ID 的 base64url 文本</param>
    /// <param name="rawIdText">原始凭据 ID 的 base64url 文本</param>
    /// <param name="rawId">解出的凭据 ID；失败时不可使用</param>
    /// <returns>类型正确、两个 ID 都解得出且一致为真</returns>
    private static bool TryReadId(string? type, string? id, string? rawIdText, out byte[] rawId)
    {
        rawId = [];
        // 两个字段是同一个 ID，内容不一致说明响应被改过或拼错了
        return string.Equals(type, PublicKeyType, StringComparison.Ordinal)
            && Base64UrlText.TryDecode(id, out var idBytes)
            && Base64UrlText.TryDecode(rawIdText, out rawId)
            && idBytes.AsSpan().SequenceEqual(rawId);
    }

    /// <summary>
    /// 解出应用保存的挑战
    /// </summary>
    /// <param name="expectedChallenge">应用保存的挑战（base64url）</param>
    /// <returns>挑战的字节</returns>
    private static byte[] DecodeChallenge(string expectedChallenge)
    {
        ArgumentNullException.ThrowIfNull(expectedChallenge);
        return Base64UrlText.TryDecode(expectedChallenge, out var challenge)
            ? challenge
            : throw new ArgumentException("The expected challenge must be base64url.", nameof(expectedChallenge));
    }

    /// <summary>
    /// 新挑战
    /// </summary>
    /// <returns>随机挑战（base64url）</returns>
    private string NewChallenge() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(Options.ChallengeSize));

    /// <summary>
    /// 超时的毫秒数
    /// </summary>
    /// <returns>毫秒数</returns>
    private long TimeoutMilliseconds() => (long)Options.Timeout.TotalMilliseconds;

    /// <summary>
    /// 核对客户端数据：类型、挑战、来源、跨源
    /// </summary>
    /// <param name="clientData">解出的客户端数据</param>
    /// <param name="expectedType">这次仪式应有的类型</param>
    /// <param name="challenge">应用保存的挑战</param>
    /// <returns>核对不通过的错误；通过时为 <see langword="null"/></returns>
    private Error? CheckClientData(ClientData clientData, string expectedType, byte[] challenge)
    {
        // 仪式类型不对：例如拿注册的响应来登录
        if (!string.Equals(clientData.Type, expectedType, StringComparison.Ordinal))
        {
            return WebAuthnFailures.Denied(WebAuthnReasons.Type);
        }

        // 挑战是一次性的秘密，定长比较不按前缀泄露
        if (!CryptographicOperations.FixedTimeEquals(clientData.Challenge, challenge))
        {
            return WebAuthnFailures.Denied(WebAuthnReasons.Challenge);
        }

        // 来源不在允许的列表里：钓鱼站点转交的响应在这里被挡下
        if (!Options.Origins.Contains(clientData.Origin, StringComparer.Ordinal))
        {
            return WebAuthnFailures.Denied(WebAuthnReasons.Origin);
        }

        // 不接受在跨源框架里发起的仪式
        return clientData.CrossOrigin ? WebAuthnFailures.Denied(WebAuthnReasons.CrossOrigin) : null;
    }

    /// <summary>
    /// 核对认证器数据：RP ID、用户在场与验证、备份标志
    /// </summary>
    /// <param name="data">解出的认证器数据</param>
    /// <returns>核对不通过的错误；通过时为 <see langword="null"/></returns>
    private Error? CheckAuthenticatorData(AuthenticatorData data)
    {
        // 认证器是为别的 RP ID 签的
        if (!CryptographicOperations.FixedTimeEquals(data.RpIdHash, _rpIdHash))
        {
            return WebAuthnFailures.Denied(WebAuthnReasons.RelyingPartyId);
        }

        // 认证器没有确认用户在场
        if (!data.UserPresent)
        {
            return WebAuthnFailures.Denied(WebAuthnReasons.UserPresent);
        }

        // 选项要求验证用户身份，认证器却没有验证
        if (Options.UserVerification == WebAuthnRequirement.Required && !data.UserVerified)
        {
            return WebAuthnFailures.Denied(WebAuthnReasons.UserVerified);
        }

        // 已经备份却声明不可备份：标志自相矛盾
        return data.BackedUp && !data.BackupEligible ? WebAuthnFailures.Malformed(WebAuthnReasons.Flags) : null;
    }
}
