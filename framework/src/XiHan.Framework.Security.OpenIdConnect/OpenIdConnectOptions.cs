// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Security.OpenIdConnect;

/// <summary>
/// OpenID Connect 认证选项（配置节 <c>XiHan:Security:OpenIdConnect</c>）
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record OpenIdConnectOptions
{
    /// <summary>
    /// 配置节
    /// </summary>
    public const string ConfigurationSection = "XiHan:Security:OpenIdConnect";

    /// <summary>
    /// 发现文档相对签发者地址的路径
    /// </summary>
    public const string DiscoveryPath = ".well-known/openid-configuration";

    /// <summary>
    /// 签发者地址（绝对 URI，如 <c>https://login.example.com/realms/shop</c>）
    /// </summary>
    /// <remarks>
    /// 发现文档默认在其下的 <see cref="DiscoveryPath"/>
    /// </remarks>
    public required string Authority
    {
        get => field;
        init => field = IsHttpUri(value) ? value : throw new ArgumentException("The authority must be an absolute http or https URI.", nameof(value));
    }

    /// <summary>
    /// 发现文档地址
    /// </summary>
    /// <remarks>
    /// 为空时由 <see cref="Authority"/> 推出
    /// </remarks>
    public string? MetadataAddress
    {
        get => field;
        init => field = value is null || IsHttpUri(value) ? value : throw new ArgumentException("The metadata address must be an absolute http or https URI.", nameof(value));
    }

    /// <summary>
    /// 期望的签发者
    /// </summary>
    /// <remarks>
    /// 为空时取发现文档里的 <c>issuer</c>
    /// </remarks>
    public string? Issuer { get; init; }

    /// <summary>
    /// 期望的受众
    /// </summary>
    /// <remarks>
    /// <see cref="ValidateAudience"/> 为真（缺省）时必填，通常是本 API 的标识或客户端 ID
    /// </remarks>
    public string? Audience { get; init; }

    /// <summary>
    /// 是否校验受众
    /// </summary>
    /// <remarks>
    /// 缺省是，此时 <see cref="Audience"/> 必填：多个应用共用一个身份提供方（Entra、Google、Auth0，或同一 realm 下的多个客户端）时，发给别的应用的令牌也由同一签发者签名，不校验受众就会被接受。只有签发者只为本 API 签发令牌时才显式关掉（ADR-0180）
    /// </remarks>
    public bool ValidateAudience { get; init; } = true;

    /// <summary>
    /// 发现文档与 JWKS 是否必须经 HTTPS 取得
    /// </summary>
    /// <remarks>
    /// 默认是，只在本地开发时关闭
    /// </remarks>
    public bool RequireHttpsMetadata { get; init; } = true;

    /// <summary>
    /// 校验有效期时允许的时钟偏移
    /// </summary>
    /// <remarks>
    /// 默认 60 秒
    /// </remarks>
    public TimeSpan ClockSkew
    {
        get => field;
        init => field = value >= TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The clock skew must not be negative.");
    } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// 元数据的自动刷新间隔
    /// </summary>
    /// <remarks>
    /// 默认 12 小时
    /// </remarks>
    public TimeSpan RefreshInterval
    {
        get => field;
        init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The refresh interval must be positive.");
    } = TimeSpan.FromHours(12);

    /// <summary>
    /// 两次按需刷新（未知签名密钥触发）之间的最短间隔，也是刷新失败后沿用旧密钥的时长
    /// </summary>
    /// <remarks>
    /// 默认 5 分钟
    /// </remarks>
    public TimeSpan MinimumRefreshInterval
    {
        get => field;
        init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The minimum refresh interval must be positive.");
    } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// 取发现文档或 JWKS 的 HTTP 超时
    /// </summary>
    /// <remarks>
    /// 默认 30 秒
    /// </remarks>
    public TimeSpan BackchannelTimeout
    {
        get => field;
        init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The backchannel timeout must be positive.");
    } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 作为主体 ID 的声明类型
    /// </summary>
    /// <remarks>
    /// 默认 <c>sub</c>
    /// </remarks>
    public string NameClaim
    {
        get => field;
        init => field = !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException("The subject claim type must not be empty.", nameof(value));
    } = "sub";

    /// <summary>
    /// 发现文档的最终地址：<see cref="MetadataAddress"/>，否则 <see cref="Authority"/> 下的 <see cref="DiscoveryPath"/>
    /// </summary>
    /// <returns>发现文档的绝对地址</returns>
    /// <exception cref="InvalidOperationException"><see cref="RequireHttpsMetadata"/> 为真而地址不是 HTTPS</exception>
    public Uri ResolveMetadataAddress()
    {
        // 写了发现文档地址就用它，否则在签发者地址后面拼固定路径
        var address = MetadataAddress is { } explicitAddress
            ? new Uri(explicitAddress, UriKind.Absolute)
            : new Uri(Authority.EndsWith('/') ? Authority + DiscoveryPath : Authority + "/" + DiscoveryPath, UriKind.Absolute);
        return !RequireHttpsMetadata || address.Scheme == Uri.UriSchemeHttps
            ? address
            : throw new InvalidOperationException($"The OpenID Connect metadata address '{address}' must use HTTPS; set {ConfigurationSection}:RequireHttpsMetadata to false only for local development.");
    }

    /// <summary>
    /// 确认要校验受众时给了受众
    /// </summary>
    /// <exception cref="ArgumentException"><see cref="ValidateAudience"/> 为真而 <see cref="Audience"/> 为空</exception>
    public void EnsureAudience()
    {
        if (ValidateAudience && string.IsNullOrWhiteSpace(Audience))
        {
            throw new ArgumentException($"{ConfigurationSection}:Audience is required: without it, tokens the same issuer signed for other applications are accepted. Set {ConfigurationSection}:ValidateAudience to false only when the issuer signs tokens for this API alone.");
        }
    }

    /// <summary>
    /// 从配置读取
    /// </summary>
    /// <remarks>
    /// <c>Authority</c> 必填，各时长以秒为单位（<c>ClockSkewSeconds</c>、<c>RefreshIntervalSeconds</c>、<c>MinimumRefreshIntervalSeconds</c>、<c>BackchannelTimeoutSeconds</c>）：<c>ClockSkewSeconds</c> 可以是 0，其余必须为正。时长与两个布尔键不合规时以带配置键的 <see cref="ArgumentException"/> 拒绝
    /// </remarks>
    /// <param name="configuration">应用配置，选项从其中的 <c>XiHan:Security:OpenIdConnect</c> 节读取</param>
    /// <returns>读出并核对过的选项；没写的项保持默认值</returns>
    public static OpenIdConnectOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var options = new OpenIdConnectOptions
        {
            Authority = configuration[$"{ConfigurationSection}:Authority"] ?? throw new ArgumentException($"{ConfigurationSection}:Authority is required."),
            MetadataAddress = configuration[$"{ConfigurationSection}:MetadataAddress"],
            Issuer = configuration[$"{ConfigurationSection}:Issuer"],
            Audience = configuration[$"{ConfigurationSection}:Audience"],
        };

        var section = configuration.GetSection(ConfigurationSection);
        // 以下各项都是写了才覆盖默认值
        if (ConfigurationValues.ReadBoolean(section, "ValidateAudience") is { } validateAudience)
        {
            options = options with { ValidateAudience = validateAudience };
        }

        if (ConfigurationValues.ReadBoolean(section, "RequireHttpsMetadata") is { } requireHttps)
        {
            options = options with { RequireHttpsMetadata = requireHttps };
        }

        // 只有时钟偏移允许 0；其余三个时长与属性一致必须为正，0 在读配置处带着配置键拒绝，不留给属性
        if (ConfigurationValues.ReadSeconds(section, "ClockSkewSeconds", allowZero: true) is { } clockSkew)
        {
            options = options with { ClockSkew = clockSkew };
        }

        if (ConfigurationValues.ReadSeconds(section, "RefreshIntervalSeconds") is { } refresh)
        {
            options = options with { RefreshInterval = refresh };
        }

        if (ConfigurationValues.ReadSeconds(section, "MinimumRefreshIntervalSeconds") is { } minimum)
        {
            options = options with { MinimumRefreshInterval = minimum };
        }

        if (ConfigurationValues.ReadSeconds(section, "BackchannelTimeoutSeconds") is { } timeout)
        {
            options = options with { BackchannelTimeout = timeout };
        }

        if (configuration[$"{ConfigurationSection}:NameClaim"] is { } nameClaim)
        {
            options = options with { NameClaim = nameClaim };
        }

        // 启动时就暴露地址与 HTTPS 要求的冲突、缺受众，而不是等到第一次认证
        _ = options.ResolveMetadataAddress();
        options.EnsureAudience();
        return options;
    }

    /// <summary>
    /// 是否为绝对的 http / https URI
    /// </summary>
    /// <param name="value">要检查的文本</param>
    /// <returns>是绝对的 http 或 https 地址为真</returns>
    private static bool IsHttpUri(string? value)
        => Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
}
