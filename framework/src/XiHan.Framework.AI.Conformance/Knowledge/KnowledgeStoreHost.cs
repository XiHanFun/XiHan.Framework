// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.AI.Abstractions.Knowledge;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Conformance.Knowledge;

/// <summary>
/// 知识库存储套件的夹具：被测存储、它接受的向量维度，以及释放句柄
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class KnowledgeStoreHost : IAsyncDisposable
{
    /// <summary>
    /// 释放句柄
    /// </summary>
    private readonly IAsyncDisposable _host;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="store">被测存储</param>
    /// <param name="dimensions">被测存储接受的向量维度，至少为 1</param>
    /// <param name="host">夹具背后的宿主，随夹具一起释放</param>
    public KnowledgeStoreHost(IKnowledgeStore store, int dimensions, IAsyncDisposable host)
    {
        Store = store ?? throw new ArgumentNullException(nameof(store));
        ArgumentOutOfRangeException.ThrowIfLessThan(dimensions, 1);
        Dimensions = dimensions;
        _host = host ?? throw new ArgumentNullException(nameof(host));
    }

    /// <summary>
    /// 被测存储
    /// </summary>
    public IKnowledgeStore Store { get; }

    /// <summary>
    /// 向量维度
    /// </summary>
    public int Dimensions { get; }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _host.DisposeAsync();
}
