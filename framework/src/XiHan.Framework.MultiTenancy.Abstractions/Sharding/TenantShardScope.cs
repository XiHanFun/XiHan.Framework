// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.MultiTenancy.Abstractions.Sharding;

/// <summary>
/// 管道外给服务作用域绑定租户分片
/// </summary>
/// <remarks>
/// 作用域服务（RFC-0007，ADR-0057）。后台写入、作业与租户库初始化自己建作用域、不经 <c>App.InvokeAsync</c>，在首次创建持久化客户端之前绑定，客户端就带上分片连接；不看租户是否启用，也不受应用是否在服务状态影响。显式绑定优先于调用上下文里的分片。工作单元的租户仍由调用方给出，应与绑定的租户一致
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class TenantShardScope
{
    /// <summary>
    /// 分片解析器
    /// </summary>
    /// <remarks>
    /// 没有装配分片能力时为 <see langword="null"/>
    /// </remarks>
    private readonly ITenantShardResolver? _resolver;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="resolver">分片解析器；没有装配分片能力时为 <see langword="null"/></param>
    public TenantShardScope(ITenantShardResolver? resolver = null)
    {
        _resolver = resolver;
    }

    /// <summary>
    /// 显式绑定的分片
    /// </summary>
    /// <remarks>
    /// 没有绑定为无值
    /// </remarks>
    public Maybe<TenantShard> Shard { get; private set; }

    /// <summary>
    /// 作用域的持久化客户端是否已经取过连接
    /// </summary>
    /// <remarks>
    /// 取过之后不能再绑定
    /// </remarks>
    public bool IsConnected { get; private set; }

    /// <summary>
    /// 绑定一个分片
    /// </summary>
    /// <remarks>
    /// 客户端已经取过连接、或已绑定另一个分片时抛出 <see cref="InvalidOperationException"/>；同一个分片重复绑定无副作用
    /// </remarks>
    /// <param name="shard">要绑定的分片</param>
    public void Bind(TenantShard shard)
    {
        ArgumentNullException.ThrowIfNull(shard);
        // 已经绑定过：同一个连接再绑一次是空操作，换另一个就报错
        if (Shard.TryGetValue(out var bound))
        {
            if (SameConnection(bound, shard))
            {
                return;
            }

            throw new InvalidOperationException($"The scope is already bound to the shard of tenant '{bound.TenantId}' and cannot be rebound to tenant '{shard.TenantId}'.");
        }

        // 客户端已经按原来的连接建好：现在绑定也不会生效，直接报错
        if (IsConnected)
        {
            throw new InvalidOperationException($"The scope's persistence client was already created; bind the shard of tenant '{shard.TenantId}' before resolving persistence services.");
        }

        Shard = Maybe.Some(shard);
    }

    /// <summary>
    /// 按租户 ID 解析分片并绑定
    /// </summary>
    /// <remarks>
    /// 返回解析出的分片：共库租户或没有装配分片能力时成功且无值、不绑定；解析失败返回错误、不绑定。不看租户是否启用
    /// </remarks>
    /// <param name="tenantId">租户 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>解析出的分片；无值时没有绑定，解析失败时为对应的错误</returns>
    public async ValueTask<Result<Maybe<TenantShard>>> BindTenantAsync(string tenantId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        // 没有装配分片能力：所有租户共用默认连接
        if (_resolver is null)
        {
            return Result.Success(Maybe.None<TenantShard>());
        }

        var resolved = await _resolver.ResolveAsync(tenantId, cancellationToken).ConfigureAwait(false);
        // 解析出分片才绑定；共库或失败时作用域保持原样
        if (resolved.TryGetValue(out var found) && found.TryGetValue(out var shard))
        {
            Bind(shard);
        }

        return resolved;
    }

    /// <summary>
    /// 记下客户端已经取过连接
    /// </summary>
    /// <remarks>
    /// 由 <see cref="TenantShardBinding.Resolve"/> 在持久化 Provider 创建客户端时调用
    /// </remarks>
    internal void MarkConnected() => IsConnected = true;

    /// <summary>
    /// 两个分片是否指向同一个连接
    /// </summary>
    /// <param name="left">一个分片</param>
    /// <param name="right">另一个分片</param>
    /// <returns>租户、连接串与数据库类型都相同为真；附加属性不参与比较</returns>
    private static bool SameConnection(TenantShard left, TenantShard right)
        => string.Equals(left.TenantId, right.TenantId, StringComparison.Ordinal)
            && string.Equals(left.ConnectionString, right.ConnectionString, StringComparison.Ordinal)
            && string.Equals(left.Provider, right.Provider, StringComparison.Ordinal);
}
