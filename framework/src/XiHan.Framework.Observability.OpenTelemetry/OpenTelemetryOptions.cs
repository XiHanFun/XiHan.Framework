// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Reflection;
using Microsoft.Extensions.Configuration;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Observability.OpenTelemetry;

/// <summary>
/// OpenTelemetry 选项
/// </summary>
/// <remarks>
/// 从配置节 <c>XiHan:Observability:OpenTelemetry</c> 显式读取：<c>ServiceName</c>、<c>ServiceVersion</c>、<c>Tracing</c>、<c>Metrics</c>、<c>Logging</c>、<c>SamplingRatio</c>、<c>Otlp:Enabled</c>、<c>Otlp:Endpoint</c>、<c>Otlp:Protocol</c>、<c>Console</c>、<c>Sources</c>（逗号分隔）、<c>Meters</c>（逗号分隔）
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed record OpenTelemetryOptions
{
    /// <summary>
    /// 配置节
    /// </summary>
    public const string ConfigurationSection = "XiHan:Observability:OpenTelemetry";

    /// <summary>
    /// 资源属性 <c>service.name</c>
    /// </summary>
    /// <remarks>
    /// 默认入口程序集名。不能为空白，也不能有孤立的代理项（ADR-0334）：服务名随每个信号编成 UTF-8 发给后端，宽松编码之后两个只差在孤立代理项上的服务在后端是同一个
    /// </remarks>
    public string ServiceName
    {
        get => field;
        init
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            field = !UnicodeText.HasLoneSurrogate(value) ? value : throw new ArgumentException("The service name must not contain lone surrogates.", nameof(value));
        }
    } = Assembly.GetEntryAssembly()?.GetName().Name ?? "xihan";

    /// <summary>
    /// 资源属性 <c>service.version</c>
    /// </summary>
    /// <remarks>
    /// 默认入口程序集版本
    /// </remarks>
    public string? ServiceVersion { get; init; } = Assembly.GetEntryAssembly()?.GetName().Version?.ToString();

    /// <summary>
    /// 是否导出追踪
    /// </summary>
    /// <remarks>
    /// 默认开
    /// </remarks>
    public bool Tracing { get; init; } = true;

    /// <summary>
    /// 是否导出指标
    /// </summary>
    /// <remarks>
    /// 默认开
    /// </remarks>
    public bool Metrics { get; init; } = true;

    /// <summary>
    /// 是否把 <c>Microsoft.Extensions.Logging</c> 的日志经 OpenTelemetry 导出
    /// </summary>
    /// <remarks>
    /// 默认开
    /// </remarks>
    public bool Logging { get; init; } = true;

    /// <summary>
    /// 根 Span 的采样比例，0 到 1
    /// </summary>
    /// <remarks>
    /// 有上游决定的沿用上游。默认 1
    /// </remarks>
    public double SamplingRatio
    {
        get => field;
        init => field = value is >= 0 and <= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The sampling ratio must be between 0 and 1.");
    } = 1;

    /// <summary>
    /// 是否启用 OTLP 导出器
    /// </summary>
    /// <remarks>
    /// <see langword="null"/>（默认）表示自动：配置了 <see cref="OtlpEndpoint"/> 或环境变量 <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> 时启用
    /// </remarks>
    public bool? Otlp { get; init; }

    /// <summary>
    /// OTLP 端点
    /// </summary>
    /// <remarks>
    /// 为空时导出器按标准环境变量与默认端口决定
    /// </remarks>
    public Uri? OtlpEndpoint { get; init; }

    /// <summary>
    /// OTLP 协议
    /// </summary>
    /// <remarks>
    /// 默认 gRPC，只与 <see cref="OtlpEndpoint"/> 一起生效；配置里写了协议却没写端点时 <see cref="FromConfiguration"/> 抛出参数异常。没有端点时导出器按标准环境变量 <c>OTEL_EXPORTER_OTLP_PROTOCOL</c> 决定协议
    /// </remarks>
    public OtlpProtocol OtlpProtocol { get; init; }

    /// <summary>
    /// 是否同时写到控制台导出器（开发用）
    /// </summary>
    /// <remarks>
    /// 默认关
    /// </remarks>
    public bool Console { get; init; }

    /// <summary>
    /// 在默认之外额外订阅的 Activity 源
    /// </summary>
    public IReadOnlyList<string> Sources { get; init; } = [];

    /// <summary>
    /// 在默认之外额外订阅的 Meter
    /// </summary>
    public IReadOnlyList<string> Meters { get; init; } = [];

    /// <summary>
    /// 是否应启用 OTLP 导出器：显式设置优先，否则看端点配置与标准环境变量
    /// </summary>
    public bool ExportsOtlp => Otlp ?? (OtlpEndpoint is not null || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(OpenTelemetryDefaults.OtlpEndpointVariable)));

    /// <summary>
    /// 从配置读取
    /// </summary>
    /// <param name="configuration">应用的根配置</param>
    /// <returns>配置覆盖后的选项；没写的键用默认值</returns>
    public static OpenTelemetryOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(ConfigurationSection);
        var options = new OpenTelemetryOptions();
        // 写了的键才覆盖，没写的保留由入口程序集得出的默认值
        if (section["ServiceName"] is { } name)
        {
            options = options with { ServiceName = name };
        }

        if (section["ServiceVersion"] is { } version)
        {
            options = options with { ServiceVersion = version };
        }

        options = options with
        {
            Tracing = ConfigurationValues.ReadBoolean(section, "Tracing") ?? options.Tracing,
            Metrics = ConfigurationValues.ReadBoolean(section, "Metrics") ?? options.Metrics,
            Logging = ConfigurationValues.ReadBoolean(section, "Logging") ?? options.Logging,
            Console = ConfigurationValues.ReadBoolean(section, "Console") ?? options.Console,
        };
        // 采样比例写了就必须是 0 到 1 的数，否则装配失败
        if (section["SamplingRatio"] is { } ratio)
        {
            options = double.TryParse(ratio, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && parsed is >= 0 and <= 1
                ? options with { SamplingRatio = parsed }
                : throw new ArgumentException($"{ConfigurationSection}:SamplingRatio must be a number between 0 and 1, but was '{ratio}'.");
        }

        // 没写开关时保持自动判定：有端点才导出
        if (ConfigurationValues.ReadBoolean(section, "Otlp:Enabled") is { } enabled)
        {
            options = options with { Otlp = enabled };
        }

        // 端点必须是绝对地址，否则装配失败
        if (section["Otlp:Endpoint"] is { } endpoint && !string.IsNullOrWhiteSpace(endpoint))
        {
            options = Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
                ? options with { OtlpEndpoint = uri }
                : throw new ArgumentException($"{ConfigurationSection}:Otlp:Endpoint must be an absolute URI, but was '{endpoint}'.");
        }

        if (ConfigurationValues.ReadEnum<OtlpProtocol>(section, "Otlp:Protocol") is { } protocol)
        {
            options = options with { OtlpProtocol = protocol };

            // 没有端点时导出器只看标准环境变量，配置里的协议不会生效：在装配时报出来，不静默忽略（RFC-0023）
            if (options.OtlpEndpoint is null)
            {
                throw new ArgumentException($"{ConfigurationSection}:Otlp:Protocol only applies together with {ConfigurationSection}:Otlp:Endpoint; set the endpoint as well, or leave both unset and use OTEL_EXPORTER_OTLP_ENDPOINT and OTEL_EXPORTER_OTLP_PROTOCOL.");
            }
        }

        return options with { Sources = List(section, "Sources"), Meters = List(section, "Meters") };
    }

    /// <summary>
    /// 读逗号分隔的名字列表
    /// </summary>
    /// <param name="section">本包的配置节</param>
    /// <param name="key">节内的键</param>
    /// <returns>去掉空白与空项的名字；没有这个键时为空数组</returns>
    private static string[] List(IConfiguration section, string key)
        => section[key] is { } text ? text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [];
}
