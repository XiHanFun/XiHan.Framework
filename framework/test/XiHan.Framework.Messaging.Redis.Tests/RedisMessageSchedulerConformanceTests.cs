// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Conformance;

namespace XiHan.Framework.Messaging.Redis.Tests;

/// <summary>
/// 让 <see cref="RedisMessagingFeature"/> 对真实 Redis 跑延迟投递的一致性套件
/// </summary>
/// <remarks>
/// 未设置 <c>XIHAN_TEST_REDIS</c> 时跳过。每个用例一个独立的键前缀，结束时删掉前缀下的键（延迟集合的键以 <c>{</c> 开头，另行删掉）。判定到期用服务端时间，不跑宿主时钟的用例；排期在 Redis 里，跑重启用例；容量用例把每个主题的上限配成 4（ADR-0366）
/// </remarks>
public sealed class RedisMessageSchedulerConformanceTests : MessageSchedulerConformance, IAsyncDisposable
{
    /// <summary>
    /// 本用例的键前缀
    /// </summary>
    private readonly string _prefix = RedisTestServer.NewPrefix();

    /// <inheritdoc />
    protected override bool IsDurable => true;

    /// <inheritdoc />
    protected override int? Capacity => 4;

    /// <inheritdoc />
    protected override IEnumerable<KeyValuePair<string, string?>> CapacityConfiguration => [new("XiHan:Messaging:Redis:MaxScheduledMessages", "4")];

    /// <inheritdoc />
    protected override IEnumerable<KeyValuePair<string, string?>> Configuration =>
    [
        new("XiHan:Messaging:Redis:Configuration", RedisTestServer.Configuration),
        new("XiHan:Messaging:Redis:KeyPrefix", _prefix),
    ];

    /// <inheritdoc />
    protected override IFeature CreateFeature()
    {
        RedisTestServer.RequireConfiguration();
        return new RedisMessagingFeature();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await RedisTestServer.DeleteKeysAsync(_prefix);
        await RedisTestServer.DeleteKeysAsync("{" + _prefix);
    }
}
