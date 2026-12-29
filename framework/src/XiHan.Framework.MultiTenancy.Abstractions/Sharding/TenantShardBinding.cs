// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.MultiTenancy.Abstractions.Sharding;

/// <summary>
/// 把当前调用的租户分片表示成连接绑定
/// </summary>
/// <remarks>
/// 供持久化 Provider 在作用域内创建客户端时替换应用默认连接。绑定主值是分片连接串，属性并入分片属性并带 <c>tenant</c> 与 <c>provider</c>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class TenantShardBinding
{
    /// <summary>
    /// 作用域带分片时返回分片绑定，否则返回 <see cref="Maybe.None{T}"/>
    /// </summary>
    /// <remarks>
    /// 先看 <see cref="TenantShardScope"/> 的显式绑定，再看 Tenant 阶段写进当前调用上下文的分片；不触存储、不阻塞。持久化 Provider 在创建客户端时调用，此后作用域不能再绑定分片（ADR-0057）
    /// </remarks>
    /// <param name="scopedServices">当前服务作用域</param>
    /// <param name="bindingName">没有默认绑定时用的绑定名</param>
    /// <param name="bindingType">没有默认绑定时用的绑定类型</param>
    /// <param name="fallback">应用的默认绑定；它的名字、类型与属性作为底子</param>
    /// <returns>指向分片的绑定；没有分片时无值，调用方用默认绑定</returns>
    public static Maybe<BindingValue> Resolve(IServiceProvider scopedServices, string bindingName, string bindingType, Maybe<BindingValue> fallback)
    {
        ArgumentNullException.ThrowIfNull(scopedServices);
        ArgumentException.ThrowIfNullOrWhiteSpace(bindingName);
        ArgumentException.ThrowIfNullOrWhiteSpace(bindingType);
        // 标记作用域已经取过连接，此后不能再绑定分片
        var scope = scopedServices.GetService<TenantShardScope>();
        scope?.MarkConnected();
        var chosen = scope is { Shard.HasValue: true } ? scope.Shard : InvocationShard(scopedServices);
        // 两处都没有分片：共库租户或无租户
        if (!chosen.TryGetValue(out var shard))
        {
            return Maybe.None<BindingValue>();
        }

        // 属性由低到高叠加：默认绑定的、分片自己的、最后是租户 ID 与数据库类型
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        // 先拷贝默认绑定的属性，分片里没写的沿用它
        if (fallback.TryGetValue(out var original))
        {
            foreach (var (key, value) in original.Properties)
            {
                properties[key] = value;
            }
        }

        foreach (var (key, value) in shard.Properties)
        {
            properties[key] = value;
        }

        properties[TenantShardKeys.TenantProperty] = shard.TenantId;
        // 分片指明了数据库类型才写，没指明时沿用默认绑定的
        if (shard.Provider is not null)
        {
            properties[TenantShardKeys.ProviderProperty] = shard.Provider;
        }

        return Maybe.Some(new BindingValue { Name = original?.Name ?? bindingName, Type = original?.Type ?? bindingType, Value = shard.ConnectionString, Properties = properties });
    }

    /// <summary>
    /// 当前调用上下文里的分片
    /// </summary>
    /// <param name="scopedServices">当前服务作用域</param>
    /// <returns>调用上下文里的分片；不在调用内或没有分片时无值</returns>
    private static Maybe<TenantShard> InvocationShard(IServiceProvider scopedServices)
        => scopedServices.GetService<IInvocationAccessor>() is { } accessor && accessor.Current.TryGetValue(out var context) ? context.FindTenantShard() : Maybe.None<TenantShard>();
}
