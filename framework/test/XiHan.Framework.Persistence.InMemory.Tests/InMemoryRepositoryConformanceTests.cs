// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Persistence.Conformance;

namespace XiHan.Framework.Persistence.InMemory.Tests;

/// <summary>
/// 内存 Provider 跑一致性套件
/// </summary>
/// <remarks>
/// 每个用例一个新的特性实例，因而存储也是全新的
/// </remarks>
public sealed class InMemoryRepositoryConformanceTests : RepositoryConformance
{
    /// <inheritdoc />
    protected override IFeature CreateFeature() => new InMemoryPersistenceFeature();

    /// <inheritdoc />
    /// <remarks>
    /// 内存实现没有行锁，后提交的一方以并发冲突结束
    /// </remarks>
    protected override bool LockingReadsWait => false;
}
