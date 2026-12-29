// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Messaging.Redis.Tests;

/// <summary>
/// 延迟集合的键与分数（ADR-0366）
/// </summary>
/// <remarks>
/// 键与流落在同一个集群槽：流键不带花括号时整个流键作哈希标签，带花括号时照前缀的标签加后缀；分数是最早投递时刻的 Unix 毫秒数，不足一毫秒向上取整
/// </remarks>
public sealed class RedisDelayedKeyTests
{
    [Fact]
    public void DelayedKey_SharesTheSlotOfTheStream()
    {
        Assert.Equal("{xihan:messaging:orders}:delayed", RedisMessageBroker.DelayedKeyOf(new RedisMessagingOptions { Configuration = "localhost" }, "orders").ToString());
        Assert.Equal("{app}:orders:delayed", RedisMessageBroker.DelayedKeyOf(new RedisMessagingOptions { Configuration = "localhost", KeyPrefix = "{app}:" }, "orders").ToString());
    }

    [Fact]
    public void DueMilliseconds_RoundsSubMillisecondsUp()
    {
        var instant = new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);
        var milliseconds = instant.ToUnixTimeMilliseconds();

        Assert.Equal(milliseconds, RedisMessageBroker.DueMilliseconds(instant));
        Assert.Equal(milliseconds + 1, RedisMessageBroker.DueMilliseconds(instant.AddTicks(1)));
        Assert.Equal(milliseconds, RedisMessageBroker.DueMilliseconds(instant.ToOffset(TimeSpan.FromHours(8))));
        Assert.Equal(-1, RedisMessageBroker.DueMilliseconds(DateTimeOffset.UnixEpoch.AddTicks(-TimeSpan.TicksPerMillisecond - 1)));
    }
}
