// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Caching.Abstractions.Locking;

namespace XiHan.Framework.Caching.Abstractions.Tests;

/// <summary>
/// <see cref="LockOptions"/>
/// </summary>
/// <remarks>
/// 缺省只试一次、不续期；存活时间、等待时间、重试与续期间隔越界在构造或 <c>init</c> 时抛出，续期间隔必须小于存活时间的一半（ADR-0369）
/// </remarks>
public sealed class LockOptionsTests
{
    [Fact]
    public void Defaults_TryOnce_AndDoNotRenew()
    {
        var options = new LockOptions(TimeSpan.FromSeconds(30));

        Assert.Equal(TimeSpan.FromSeconds(30), options.TimeToLive);
        Assert.Equal(TimeSpan.Zero, options.WaitTime);
        Assert.Equal(TimeSpan.FromMilliseconds(100), options.RetryInterval);
        Assert.Equal(LockOptions.DefaultRetryInterval, options.RetryInterval);
        Assert.Null(options.RenewInterval);
    }

    [Fact]
    public void RenewInterval_MustBeLessThanHalfOfTheTimeToLive()
    {
        var ttl = TimeSpan.FromSeconds(30);

        Assert.Equal(TimeSpan.FromSeconds(10), new LockOptions(ttl) { RenewInterval = ttl / 3 }.RenewInterval);
        Assert.Equal(TimeSpan.FromMilliseconds(14_999), new LockOptions(ttl) { RenewInterval = TimeSpan.FromMilliseconds(14_999) }.RenewInterval);
        Assert.Throws<ArgumentOutOfRangeException>(() => new LockOptions(ttl) { RenewInterval = ttl / 2 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new LockOptions(ttl) { RenewInterval = ttl });
        Assert.Throws<ArgumentOutOfRangeException>(() => new LockOptions(ttl) { RenewInterval = TimeSpan.Zero });
        Assert.Throws<ArgumentOutOfRangeException>(() => new LockOptions(ttl) { RenewInterval = TimeSpan.FromTicks(1) });

        // with 表达式照样按原存活时间核对
        var renewing = new LockOptions(ttl) { RenewInterval = ttl / 3 };
        Assert.Throws<ArgumentOutOfRangeException>(() => renewing with { RenewInterval = ttl / 2 });
        Assert.Null((renewing with { RenewInterval = null }).RenewInterval);
    }

    [Fact]
    public void OutOfRangeValues_Throw()
    {
        Assert.Throws<ArgumentOutOfRangeException>(static () => new LockOptions(TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(static () => new LockOptions(TimeSpan.FromSeconds(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(static () => new LockOptions(TimeSpan.FromSeconds(1)) { WaitTime = TimeSpan.FromTicks(-1) });
        Assert.Throws<ArgumentOutOfRangeException>(static () => new LockOptions(TimeSpan.FromSeconds(1)) { RetryInterval = TimeSpan.Zero });
        Assert.Throws<ArgumentOutOfRangeException>(static () => new LockOptions(TimeSpan.FromSeconds(1)) { RetryInterval = TimeSpan.FromMilliseconds(4_294_967_295) });
        Assert.Equal(TimeSpan.FromMilliseconds(4_294_967_294), new LockOptions(TimeSpan.FromSeconds(1)) { RetryInterval = TimeSpan.FromMilliseconds(4_294_967_294) }.RetryInterval);
        Assert.Equal(TimeSpan.FromMilliseconds(1), new LockOptions(TimeSpan.FromSeconds(1)) { RetryInterval = TimeSpan.FromMilliseconds(1) }.RetryInterval);
    }
}
