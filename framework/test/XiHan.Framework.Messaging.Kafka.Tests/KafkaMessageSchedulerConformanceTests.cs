// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Conformance;

namespace XiHan.Framework.Messaging.Kafka.Tests;

/// <summary>
/// 让 <see cref="KafkaMessagingFeature"/> 对真实 Kafka 跑延迟投递的一致性套件
/// </summary>
/// <remarks>
/// 未设置 <c>XIHAN_TEST_KAFKA</c> 时跳过。每个用例用独立的主题前缀与消费组；档位主题在第一次写入时由 broker 自动建出（测试集群开着自动建主题），转发循环的正则订阅在元数据刷新（30 秒）之后才接上新建的档位主题，等待放宽到 60 秒。档位里的停留按消息的时间戳算，不跑宿主时钟的用例；主题持久，跑重启用例；没有容量上限（ADR-0366）
/// </remarks>
public sealed class KafkaMessageSchedulerConformanceTests : MessageSchedulerConformance
{
    /// <summary>
    /// 本用例的主题前缀与消费组
    /// </summary>
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..12];

    /// <inheritdoc />
    protected override TimeSpan DeliveryTimeout => TimeSpan.FromSeconds(60);

    /// <inheritdoc />
    protected override bool IsDurable => true;

    /// <inheritdoc />
    protected override IEnumerable<KeyValuePair<string, string?>> Configuration =>
    [
        new("XiHan:Messaging:Kafka:BootstrapServers", Environment.GetEnvironmentVariable(KafkaMessagingConformanceTests.EnvironmentVariable)),
        new("XiHan:Messaging:Kafka:TopicPrefix", $"xihan-test.{_suffix}."),
        new("XiHan:Messaging:Kafka:ConsumerGroup", $"xihan-test-{_suffix}"),
    ];

    /// <inheritdoc />
    protected override IFeature CreateFeature()
    {
        Assert.SkipWhen(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(KafkaMessagingConformanceTests.EnvironmentVariable)), $"Set the environment variable {KafkaMessagingConformanceTests.EnvironmentVariable} to Kafka bootstrap servers to run this test.");
        return new KafkaMessagingFeature();
    }
}
