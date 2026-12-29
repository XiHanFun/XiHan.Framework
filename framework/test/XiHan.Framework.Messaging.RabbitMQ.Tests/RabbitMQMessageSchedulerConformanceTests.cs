// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Messaging.Conformance;

namespace XiHan.Framework.Messaging.RabbitMQ.Tests;

/// <summary>
/// 让 <see cref="RabbitMQMessagingFeature"/> 对真实 RabbitMQ 跑延迟投递的一致性套件
/// </summary>
/// <remarks>
/// 未设置 <c>XIHAN_TEST_RABBITMQ</c> 时跳过。每个用例一个独立的队列前缀，结束时删掉延迟的路由队列、各档位队列与套件主题的队列。档位里的停留由 RabbitMQ 计时，不跑宿主时钟的用例；队列与消息持久，跑重启用例；没有容量上限（ADR-0366）
/// </remarks>
public sealed class RabbitMQMessageSchedulerConformanceTests : MessageSchedulerConformance, IAsyncDisposable
{
    /// <summary>
    /// 本次运行独有的队列前缀
    /// </summary>
    private readonly string _prefix = $"xihan-test.{Guid.NewGuid():N}.";

    /// <inheritdoc />
    protected override bool IsDurable => true;

    /// <inheritdoc />
    protected override IEnumerable<KeyValuePair<string, string?>> Configuration =>
    [
        new("XiHan:Messaging:RabbitMQ:Configuration", Environment.GetEnvironmentVariable(RabbitMQMessageBrokerConformanceTests.EnvironmentVariable)),
        new("XiHan:Messaging:RabbitMQ:QueuePrefix", _prefix),
    ];

    /// <inheritdoc />
    protected override IFeature CreateFeature()
    {
        Assert.SkipWhen(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RabbitMQMessageBrokerConformanceTests.EnvironmentVariable)), $"Set the environment variable {RabbitMQMessageBrokerConformanceTests.EnvironmentVariable} to a RabbitMQ URI to run this test.");
        return new RabbitMQMessagingFeature();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        var uri = Environment.GetEnvironmentVariable(RabbitMQMessageBrokerConformanceTests.EnvironmentVariable);
        if (string.IsNullOrWhiteSpace(uri))
        {
            return;
        }

        await using var connection = await RabbitMQMessageBroker.CreateFactory(new RabbitMQMessagingOptions { Configuration = uri }).CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();
        List<string> queues = [_prefix + "delay:route", _prefix + OrdersTopic, .. MessageDelayTiers.Default.Select(tier => _prefix + "delay:" + (long)tier.TotalMilliseconds)];
        foreach (var queue in queues)
        {
            // 队列不存在时删除也成功
            await channel.QueueDeleteAsync(queue, ifUnused: false, ifEmpty: false);
        }
    }
}
