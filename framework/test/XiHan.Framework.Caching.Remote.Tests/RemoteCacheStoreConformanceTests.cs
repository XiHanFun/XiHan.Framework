// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Caching.Conformance;

namespace XiHan.Framework.Caching.Remote.Tests;

/// <summary>
/// 让远程适配器 + Go 写的 cache-go 插件跑完整套 <see cref="CacheStoreConformance"/> 用例
/// </summary>
/// <remarks>
/// P4-07。本机没有 go 时跳过
/// </remarks>
public sealed class RemoteCacheStoreConformanceTests(RemoteHostFixture fixture) : CacheStoreConformance, IClassFixture<RemoteHostFixture>
{
    /// <summary>
    /// 放宽到 500 毫秒：过期在插件进程里判定，gRPC 往返让观测滞后
    /// </summary>
    protected override TimeSpan ExpirationGrace => TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// 包装加的键前缀占的字节数
    /// </summary>
    protected override int KeyPrefixBytes => PrefixedCacheStore.PrefixBytes;

    /// <summary>
    /// 共用宿主里的远程存储，按用例加随机键前缀
    /// </summary>
    protected override ICacheStore CreateStore() => new PrefixedCacheStore(fixture.Store);
}
