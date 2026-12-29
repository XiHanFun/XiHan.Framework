// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Caching.InMemory;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.InMemory;
using XiHan.Framework.MultiTenancy.InMemory;
using XiHan.Framework.Persistence.InMemory;
using XiHan.Framework.Primitives;
using XiHan.Framework.Profiles.Minimal;
using XiHan.Framework.Security.InMemory;

namespace XiHan.Framework.Profiles.Standard;

/// <summary>
/// Standard 组合
/// </summary>
/// <remarks>
/// Minimal（含本地化）加五个子系统的内存默认实现。显式 Provider 顶替同能力的默认实现
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class StandardProfile
{
    /// <summary>
    /// 装配 Standard 组合
    /// </summary>
    /// <remarks>
    /// Minimal（内核、宿主、本地化）加持久化、缓存、多租户、安全、消息的内存默认实现
    /// </remarks>
    /// <param name="builder">应用构建器</param>
    /// <returns>传入的构建器，便于连写</returns>
    public static AppBuilder UseStandardProfile(this AppBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        // 先装配 Minimal，再加上各子系统的进程内默认实现
        return builder
            .UseMinimalProfile()
            .UseFeature<InMemoryPersistenceFeature>()
            .UseFeature<InMemoryCachingFeature>()
            .UseFeature<InMemoryMultiTenancyFeature>()
            .UseFeature<InMemorySecurityFeature>()
            .UseFeature<InMemoryMessagingFeature>();
    }
}
