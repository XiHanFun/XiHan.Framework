// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Kafka;

/// <summary>
/// Kafka Provider 的选项
/// </summary>
/// <remarks>
/// 配置节 <c>XiHan:Messaging:Kafka</c>：<c>BootstrapServers</c>（绑定 <c>stream</c> 的主值优先）、<c>ConsumerGroup</c>、<c>TopicPrefix</c>、<c>HealthProbeIntervalSeconds</c>、<c>Properties:&lt;key&gt;</c>（透传给 librdkafka 的配置，如 <c>security.protocol</c>、<c>sasl.mechanism</c>；绑定的属性 <c>security.protocol</c>、<c>sasl.mechanism</c>、<c>sasl.username</c>、<c>sasl.password</c> 覆盖同名键）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record KafkaMessagingOptions
{
    /// <summary>
    /// 配置节
    /// </summary>
    public const string ConfigurationSection = "XiHan:Messaging:Kafka";

    /// <summary>
    /// 绑定 <c>stream</c> 里覆盖 <see cref="Properties"/> 同名键的属性
    /// </summary>
    /// <remarks>
    /// 只认 SASL 的凭据与用法（RFC-0016「资源绑定与配置节」）；绑定目录里的其余文件（<c>type</c>、<c>provider</c>、<c>host</c> 等）不是 librdkafka 的配置项，透传会让客户端拒绝启动
    /// </remarks>
    private static readonly string[] _boundProperties = ["security.protocol", "sasl.mechanism", "sasl.username", "sasl.password"];

    /// <summary>
    /// 引导地址，逗号分隔的 <c>host:port</c>
    /// </summary>
    public required string BootstrapServers
    {
        get => field;
        init => field = !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException("The bootstrap servers must not be empty.", nameof(value));
    }

    /// <summary>
    /// 消费组
    /// </summary>
    /// <remarks>
    /// 默认 <c>xihan</c>。同一消费组的实例分摊分区。不能有孤立的代理项：组名经客户端按宽松的 UTF-8 编码（ADR-0321）
    /// </remarks>
    public string ConsumerGroup
    {
        get => field;
        init => field = string.IsNullOrWhiteSpace(value)
            ? throw new ArgumentException("The group ID must not be empty.", nameof(value))
            : !UnicodeText.HasLoneSurrogate(value) ? value : throw new ArgumentException("The group ID must not contain lone surrogates.", nameof(value));
    } = "xihan";

    /// <summary>
    /// 主题前缀
    /// </summary>
    /// <remarks>
    /// 默认 <c>xihan.</c>。不能有孤立的代理项：主题名经客户端按宽松的 UTF-8 编码，只差在它上面的两个前缀落到同一个主题（ADR-0321）
    /// </remarks>
    public string TopicPrefix
    {
        get => field;
        init => field = !UnicodeText.HasLoneSurrogate(value) ? value : throw new ArgumentException("The topic prefix must not contain lone surrogates.", nameof(value));
    } = "xihan.";

    /// <summary>
    /// 透传给 librdkafka 的配置（生产者与消费者共用）
    /// </summary>
    /// <remarks>
    /// 如 <c>security.protocol</c>、<c>sasl.mechanism</c>、<c>sasl.username</c>、<c>ssl.ca.location</c>
    /// </remarks>
    public IReadOnlyDictionary<string, string> Properties { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// 健康项 <c>messaging.kafka.connection</c> 的重探间隔（也是单次探测的超时）
    /// </summary>
    /// <remarks>
    /// 默认 15 秒
    /// </remarks>
    public TimeSpan HealthProbeInterval
    {
        get => field;
        init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The health probe interval must be positive.");
    } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// 投递没有完成时重新投递前的等待
    /// </summary>
    /// <remarks>
    /// 默认 5 秒。死信发布没有得到确认（或投递因代理不可达等异常没有完成）时，消费者不提交位点、回退到这条消息，等这么久再重新投递，期间该分区不往后读
    /// </remarks>
    public TimeSpan RedeliveryDelay
    {
        get => field;
        init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The redelivery delay must be positive.");
    } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// 延迟投递的档位（升序）
    /// </summary>
    /// <remarks>
    /// 默认 <see cref="MessageDelayTiers.Default"/>。每个档位一个延迟主题 <c>&lt;TopicPrefix&gt;_delay.&lt;毫秒数&gt;</c>，消息进不超过剩余延迟的最大档位，到了时间按剩余延迟转发到目标主题或下一个档位（ADR-0366）。整秒，1 秒到 1 天，1 到 32 个，各不相同；赋值时排成升序。关闭了自动建主题的集群要预建全部档位主题，保留期要大于最大的档位
    /// </remarks>
    [ApiLevel(Stability.Preview, "5.0")]
    public IReadOnlyList<TimeSpan> DelayTiers
    {
        get => field;
        init => field = MessageDelayTiers.Normalize(value);
    } = MessageDelayTiers.Default;

    /// <summary>
    /// 从配置与绑定读取
    /// </summary>
    /// <remarks>
    /// <c>BootstrapServers</c>（绑定 <c>stream</c> 的主值优先于配置，RFC-0016）、<c>ConsumerGroup</c>、<c>TopicPrefix</c>、<c>HealthProbeIntervalSeconds</c>、<c>RedeliveryDelaySeconds</c>、<c>DelayTiersSeconds</c>（数组，整秒）、<c>Properties:*</c>；绑定的属性 <c>security.protocol</c>、<c>sasl.mechanism</c>、<c>sasl.username</c>、<c>sasl.password</c> 各自覆盖 <c>Properties</c> 里的同名键，空白的不算给出
    /// </remarks>
    /// <param name="configuration">应用配置，选项从其中的 <c>XiHan:Messaging:Kafka</c> 节读取</param>
    /// <param name="binding">部署环境给出的 <c>stream</c> 绑定；没有时为无值</param>
    /// <returns>读出的选项；没有配置的项保持默认值</returns>
    public static KafkaMessagingOptions FromConfiguration(IConfiguration configuration, Maybe<BindingValue> binding)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        // 绑定来自部署环境（Service Binding），给出的引导地址覆盖配置节里的同一个键（RFC-0016「资源绑定与配置节」），其余键照读配置节；
        // 主值为空的绑定不算给出了地址
        var servers = (binding.TryGetValue(out var bound) && !string.IsNullOrWhiteSpace(bound.Value) ? bound.Value : null)
            ?? configuration[$"{ConfigurationSection}:BootstrapServers"]
            ?? throw new ArgumentException($"No Kafka bootstrap servers are configured: provide the 'stream' binding or set {ConfigurationSection}:BootstrapServers.");
        var options = new KafkaMessagingOptions { BootstrapServers = servers };
        // 以下逐项读：配了才覆盖默认值，值不合法时直接抛出配置错误
        if (configuration[$"{ConfigurationSection}:ConsumerGroup"] is { } group)
        {
            options = options with { ConsumerGroup = group };
        }

        if (configuration[$"{ConfigurationSection}:TopicPrefix"] is { } prefix)
        {
            options = options with { TopicPrefix = prefix };
        }

        var section = configuration.GetSection(ConfigurationSection);
        if (ConfigurationValues.ReadSeconds(section, "HealthProbeIntervalSeconds") is { } probe)
        {
            options = options with { HealthProbeInterval = probe };
        }

        if (ConfigurationValues.ReadSeconds(section, "RedeliveryDelaySeconds") is { } redelivery)
        {
            options = options with { RedeliveryDelay = redelivery };
        }

        if (MessageDelayTiers.FromConfiguration(section, "DelayTiersSeconds") is { } tiers)
        {
            options = options with { DelayTiers = tiers };
        }

        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        // Properties 节下的键原样透传给客户端，没有值的子节跳过
        foreach (var child in configuration.GetSection($"{ConfigurationSection}:Properties").GetChildren())
        {
            if (child.Value is { } value)
            {
                properties[child.Key] = value;
            }
        }

        // 绑定给出的 SASL 凭据与用法逐项覆盖配置节的同名键（RFC-0016）：部署环境换成带认证的集群时不必改应用配置
        if (binding.TryGetValue(out var credentials))
        {
            foreach (var key in _boundProperties)
            {
                // 绑定里空白的属性不算给出，照用配置节的值
                if (credentials.Property(key).TryGetValue(out var value) && !string.IsNullOrWhiteSpace(value))
                {
                    properties[key] = value;
                }
            }
        }

        return properties.Count == 0 ? options : options with { Properties = properties };
    }
}
