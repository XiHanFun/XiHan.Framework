// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Microsoft.Extensions.Configuration;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.RabbitMQ;

/// <summary>
/// RabbitMQ Provider 选项
/// </summary>
/// <remarks>
/// 从配置节 <c>XiHan:Messaging:RabbitMQ</c> 与绑定 <c>queue</c> 显式读取（RFC-0016「资源绑定与配置节」）：绑定的主值覆盖 <c>Configuration</c>，绑定的属性 <c>username</c> / <c>password</c> 覆盖 URI 里的用户信息
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed record RabbitMQMessagingOptions
{
    /// <summary>
    /// 配置节
    /// </summary>
    public const string ConfigurationSection = "XiHan:Messaging:RabbitMQ";

    /// <summary>
    /// AMQP URI（如 <c>amqp://guest:guest@localhost:5672</c>）
    /// </summary>
    public required string Configuration
    {
        get => field;
        init => field = Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "amqp" or "amqps"
            ? value
            : throw new ArgumentException("The RabbitMQ connection must be an 'amqp://' or 'amqps://' URI.", nameof(value));
    }

    /// <summary>
    /// 覆盖 <see cref="Configuration"/> 里用户名的用户名
    /// </summary>
    /// <remarks>
    /// 为 <see langword="null"/> 时用 URI 用户信息里的。<see cref="FromConfiguration"/> 从绑定 <c>queue</c> 的属性 <c>username</c> 取；连接时以客户端的用户名设置覆盖，不改写 URI（不必为特殊字符转义）。是登录凭据的身份那一半，打印选项时与 <see cref="Password"/> 一样遮蔽（ADR-0090）
    /// </remarks>
    public string? UserName { get; init; }

    /// <summary>
    /// 覆盖 <see cref="Configuration"/> 里密码的密码
    /// </summary>
    /// <remarks>
    /// 为 <see langword="null"/> 时用 URI 用户信息里的。<see cref="FromConfiguration"/> 从绑定 <c>queue</c> 的属性 <c>password</c> 取。不进日志与错误消息
    /// </remarks>
    public string? Password { get; init; }

    /// <summary>
    /// 队列名与路由键的前缀
    /// </summary>
    /// <remarks>
    /// 默认 <c>xihan.</c>。竞争订阅的队列与主题的路由键都是前缀加主题，前缀不同的应用共用一个交换机也互不串扰。不能有孤立的代理项：队列名经客户端按宽松的 UTF-8 编码，只差在它上面的两个前缀落到同一个队列（ADR-0321）
    /// </remarks>
    public string QueuePrefix
    {
        get => field;
        init => field = !UnicodeText.HasLoneSurrogate(value) ? value : throw new ArgumentException("The queue prefix must not contain lone surrogates.", nameof(value));
    } = "xihan.";

    /// <summary>
    /// 发布用的交换机名
    /// </summary>
    /// <remarks>
    /// 默认 <c>xihan</c>：持久的 direct 交换机，发布方与订阅方都声明它，订阅方的队列以路由键绑定到它（ADR-0079）。不能为空，不能以保留前缀 <c>amq.</c> 开头，不能有孤立的代理项（ADR-0321）
    /// </remarks>
    public string Exchange
    {
        get => field;
        init => field = string.IsNullOrWhiteSpace(value) || value.StartsWith("amq.", StringComparison.Ordinal)
            ? throw new ArgumentException("The exchange name must not be empty or start with the reserved prefix 'amq.'.", nameof(value))
            : !UnicodeText.HasLoneSurrogate(value) ? value : throw new ArgumentException("The exchange name must not contain lone surrogates.", nameof(value));
    } = "xihan";

    /// <summary>
    /// 每个消费者的预取数
    /// </summary>
    /// <remarks>
    /// 默认 16
    /// </remarks>
    public ushort PrefetchCount
    {
        get => field;
        init => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The prefetch count must be positive.");
    } = 16;

    /// <summary>
    /// 健康项 <c>messaging.rabbitmq.connection</c> 的重探间隔（也是单次探测的超时）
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
    /// 延迟投递的档位（升序）
    /// </summary>
    /// <remarks>
    /// 默认 <see cref="MessageDelayTiers.Default"/>。每个档位一个 TTL 队列 <c>&lt;QueuePrefix&gt;delay:&lt;毫秒数&gt;</c>，消息进不超过剩余延迟的最大档位，到期经死信交换机回到路由队列再分档（ADR-0366）。整秒，1 秒到 1 天，1 到 32 个，各不相同；赋值时排成升序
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
    /// <c>Configuration</c>（绑定 <c>queue</c> 的主值优先于配置，RFC-0016；绑定的属性 <c>username</c> / <c>password</c> 各自覆盖 URI 里的用户名与密码）、<c>QueuePrefix</c>、<c>Exchange</c>、<c>PrefetchCount</c>、<c>HealthProbeIntervalSeconds</c>、<c>DelayTiersSeconds</c>（数组，整秒）
    /// </remarks>
    /// <param name="configuration">应用配置，选项从其中的 <c>XiHan:Messaging:RabbitMQ</c> 节读取</param>
    /// <param name="binding">部署环境给出的 <c>queue</c> 绑定；没有时为无值</param>
    /// <returns>读出的选项；没有配置的项保持默认值</returns>
    public static RabbitMQMessagingOptions FromConfiguration(IConfiguration configuration, Maybe<BindingValue> binding)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        // 绑定来自部署环境（Service Binding），给出的连接与凭据逐项覆盖配置节里的同类键（RFC-0016「资源绑定与配置节」），其余键照读配置节；
        // 空白的主值与属性不算给出。凭据只记在选项里、连接时设置，报错不带 URI 与凭据
        var connection = (binding.TryGetValue(out var bound) && !string.IsNullOrWhiteSpace(bound.Value) ? bound.Value : null)
            ?? configuration[$"{ConfigurationSection}:Configuration"]
            ?? throw new ArgumentException($"No RabbitMQ connection is configured: provide the 'queue' binding or set {ConfigurationSection}:Configuration.");

        var options = new RabbitMQMessagingOptions
        {
            Configuration = connection,
            UserName = BoundText(binding, "username"),
            Password = BoundText(binding, "password"),
        };
        // 以下逐项读：配了才覆盖默认值，值不合法时直接抛出配置错误
        if (configuration[$"{ConfigurationSection}:QueuePrefix"] is { } prefix)
        {
            options = options with { QueuePrefix = prefix };
        }

        if (configuration[$"{ConfigurationSection}:Exchange"] is { } exchange)
        {
            options = options with { Exchange = exchange };
        }

        var section = configuration.GetSection(ConfigurationSection);
        if (ConfigurationValues.ReadInt32(section, "PrefetchCount", 1, ushort.MaxValue) is { } prefetch)
        {
            options = options with { PrefetchCount = (ushort)prefetch };
        }

        if (ConfigurationValues.ReadSeconds(section, "HealthProbeIntervalSeconds") is { } probe)
        {
            options = options with { HealthProbeInterval = probe };
        }

        if (MessageDelayTiers.FromConfiguration(section, "DelayTiersSeconds") is { } tiers)
        {
            options = options with { DelayTiers = tiers };
        }

        return options;
    }

    /// <summary>
    /// 读绑定的一个非空属性
    /// </summary>
    /// <remarks>
    /// 没有绑定、没有该属性或属性空白为 <see langword="null"/>
    /// </remarks>
    /// <param name="binding">部署环境给出的绑定；没有时为无值</param>
    /// <param name="key">属性名</param>
    /// <returns>属性的值；没有给出或空白为 <see langword="null"/></returns>
    private static string? BoundText(Maybe<BindingValue> binding, string key)
        => binding.TryGetValue(out var bound) && bound.Property(key).TryGetValue(out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;

    /// <summary>
    /// 打印成员，凭据以 <see cref="Redaction.Mask"/> 代替
    /// </summary>
    /// <remarks>
    /// 记录的 <c>ToString()</c> 经它输出：对象可能整个进日志与异常消息，AMQP URI（用户信息里可能有口令）、用户名与口令不能明文出现（RFC-0014「选项里的凭据」，ADR-0090）。其余成员同编译器生成的写法；新加属性时在这里一并补上，架构测试 <c>CredentialRedactionTests</c> 会核对
    /// </remarks>
    /// <param name="builder">输出</param>
    /// <returns>总是为真：有成员打印出来</returns>
    private bool PrintMembers(StringBuilder builder)
    {
        // 凭据只打印遮蔽文本，null 仍打印为空：看得出有没有配置，看不到值
        builder.Append("Configuration = ").Append(Redaction.Redact(Configuration))
            .Append(", UserName = ").Append(Redaction.Redact(UserName))
            .Append(", Password = ").Append(Redaction.Redact(Password))
            .Append(", QueuePrefix = ").Append(QueuePrefix)
            .Append(", Exchange = ").Append(Exchange)
            .Append(", PrefetchCount = ").Append(PrefetchCount)
            .Append(", HealthProbeInterval = ").Append(HealthProbeInterval)
            .Append(", DelayTiers = [");
        // 不经构造建出的实例（序列化、测试的未初始化对象）档位可能为空：照空列表打印，ToString 不抛出
        if (DelayTiers is IReadOnlyList<TimeSpan> tiers)
        {
            builder.AppendJoin(", ", tiers);
        }

        builder.Append(']');
        return true;
    }
}
