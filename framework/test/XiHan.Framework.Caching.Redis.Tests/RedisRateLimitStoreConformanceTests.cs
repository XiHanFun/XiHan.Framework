// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Caching.Abstractions.RateLimiting;
using XiHan.Framework.Caching.Conformance;

namespace XiHan.Framework.Caching.Redis.Tests;

/// <summary>
/// 让 <see cref="RedisRateLimitStore"/> 跑完整套 <see cref="RateLimitStoreConformance"/> 用例
/// </summary>
/// <remarks>
/// 没有真实 Redis 时跳过
/// </remarks>
public sealed class RedisRateLimitStoreConformanceTests : RateLimitStoreConformance
{
    /// <summary>
    /// 放宽到 500 毫秒：网络往返让观测滞后
    /// </summary>
    protected override TimeSpan ReplenishGrace => TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// 用共享连接与随机键前缀创建存储，时间取服务端
    /// </summary>
    protected override IRateLimitStore CreateStore()
    {
        var configuration = RedisTestServer.RequireConfiguration();
        return new RedisRateLimitStore(RedisTestServer.Connect(), RedisTestServer.Options(configuration));
    }
}
