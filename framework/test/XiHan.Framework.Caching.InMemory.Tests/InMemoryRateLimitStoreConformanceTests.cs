// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Caching.Abstractions.RateLimiting;
using XiHan.Framework.Caching.Conformance;

namespace XiHan.Framework.Caching.InMemory.Tests;

/// <summary>
/// 让 <see cref="InMemoryRateLimitStore"/> 跑完整套 <see cref="RateLimitStoreConformance"/> 用例
/// </summary>
public sealed class InMemoryRateLimitStoreConformanceTests : RateLimitStoreConformance
{
    /// <summary>
    /// 用默认选项与系统时钟创建全新的限流存储
    /// </summary>
    protected override IRateLimitStore CreateStore() => new InMemoryRateLimitStore(new InMemoryCachingOptions(), TimeProvider.System);
}
