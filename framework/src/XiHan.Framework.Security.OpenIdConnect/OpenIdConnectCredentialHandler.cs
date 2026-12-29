// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions;
using XiHan.Framework.Security.Abstractions.Authentication;

namespace XiHan.Framework.Security.OpenIdConnect;

/// <summary>
/// 用签发者 JWKS 里的密钥校验 <c>Bearer</c> 令牌并映射为主体
/// </summary>
/// <remarks>
/// 签名密钥未知时按需刷新一次元数据再试
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class OpenIdConnectCredentialHandler : ICredentialHandler
{
    /// <summary>
    /// 方案名 <c>Bearer</c>
    /// </summary>
    public const string SchemeName = "Bearer";

    /// <summary>
    /// 令牌处理器
    /// </summary>
    /// <remarks>
    /// 关闭入站声明映射，声明按 JWT 原始类型名进入主体
    /// </remarks>
    private readonly JsonWebTokenHandler _handler = new() { MapInboundClaims = false };

    /// <summary>
    /// 选项
    /// </summary>
    private readonly OpenIdConnectOptions _options;

    /// <summary>
    /// 签发者元数据
    /// </summary>
    private readonly OpenIdConnectMetadataCache _metadata;

    /// <summary>
    /// 创建处理器
    /// </summary>
    /// <param name="options">选项：受众、签发者、时钟偏移与主体声明类型</param>
    /// <param name="metadata">签发者元数据的缓存，签名密钥从这里取</param>
    public OpenIdConnectCredentialHandler(OpenIdConnectOptions options, OpenIdConnectMetadataCache metadata)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        // 代码里构造的选项不经 FromConfiguration：这里再确认一次受众，缺了就不建处理器（ADR-0180）
        options.EnsureAudience();
        _metadata = metadata ?? throw new ArgumentNullException(nameof(metadata));
    }

    /// <inheritdoc />
    public string Scheme => SchemeName;

    /// <inheritdoc />
    public async ValueTask<Result<Principal>> AuthenticateAsync(AuthenticationCredential credential, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(context);
        // 头部或载荷解析不出的令牌直接拒绝，不为它访问签发者
        JsonWebToken token;
        try
        {
            token = _handler.ReadJsonWebToken(credential.Value);
        }
        catch (Exception exception) when (exception is ArgumentException or SecurityTokenException)
        {
            // 不是合法的 JWT
            return InvalidToken();
        }

        var metadata = await _metadata.GetAsync(context.CancellationToken).ConfigureAwait(false);
        // 拿不到签发者的密钥：报签发者不可用，不当作令牌无效
        if (!metadata.TryGetValue(out var current))
        {
            return metadata.Error!;
        }

        var validation = await _handler.ValidateTokenAsync(token, Parameters(current)).ConfigureAwait(false);
        if (!validation.IsValid && validation.Exception is SecurityTokenSignatureKeyNotFoundException)
        {
            // 签名密钥未知多半是签发者轮换了密钥：按需刷新（受最短间隔限制），拿到新的一份才重试
            var refreshed = await _metadata.RefreshAsync(context.CancellationToken).ConfigureAwait(false);
            if (refreshed.TryGetValue(out var latest) && !ReferenceEquals(latest, current))
            {
                validation = await _handler.ValidateTokenAsync(token, Parameters(latest)).ConfigureAwait(false);
            }
        }

        // 所有校验失败统一归为 InvalidCredential，不向调用方泄露具体原因
        if (!validation.IsValid || validation.ClaimsIdentity is null)
        {
            return InvalidToken();
        }

        // MapInboundClaims 已关闭：sub、role 等声明按原始类型名进入主体，与 JWT、ApiKey 处理器的声明形态一致
        var claims = validation.ClaimsIdentity.Claims.Select(static c => new KeyValuePair<string, string>(c.Type, c.Value)).ToList();
        var subject = validation.ClaimsIdentity.FindFirst(_options.NameClaim)?.Value;
        // 令牌有效但没有主体声明：认不出是谁，拒绝
        if (string.IsNullOrWhiteSpace(subject))
        {
            return Result.Failure<Principal>(Error.Denied(SecurityErrors.InvalidCredential, SecurityMessages.TokenSubjectMissing, MessageArguments.Of(("claim", _options.NameClaim))));
        }

        return Result.Success(new Principal(subject, SchemeName)
        {
            DisplayName = validation.ClaimsIdentity.FindFirst("name")?.Value,
            Claims = claims,
        });
    }

    /// <summary>
    /// 由选项与一份元数据推出校验参数
    /// </summary>
    /// <remarks>
    /// 签名、过期与有效期始终强制，签发者取选项覆盖或发现文档，受众缺省校验（只有显式关掉 <see cref="OpenIdConnectOptions.ValidateAudience"/> 才不校验）
    /// </remarks>
    /// <param name="metadata">签发者元数据：签发者名与签名密钥</param>
    /// <returns>校验参数</returns>
    private TokenValidationParameters Parameters(OpenIdConnectMetadata metadata) => new()
    {
        IssuerSigningKeys = metadata.SigningKeys,
        ValidateIssuerSigningKey = true,
        RequireSignedTokens = true,
        RequireExpirationTime = true,
        ValidateLifetime = true,
        ClockSkew = _options.ClockSkew,
        ValidateIssuer = true,
        ValidIssuer = _options.Issuer ?? metadata.Issuer,
        ValidateAudience = _options.ValidateAudience,
        ValidAudience = _options.Audience,
        NameClaimType = _options.NameClaim,
    };

    /// <summary>
    /// 令牌无效的失败结果
    /// </summary>
    /// <returns>凭据无效的失败结果，不带具体原因</returns>
    private static Result<Principal> InvalidToken()
        => Result.Failure<Principal>(Error.Denied(SecurityErrors.InvalidCredential, SecurityMessages.InvalidToken));
}
