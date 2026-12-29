// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Filters;

/// <summary>
/// 应用按实体登记的行级过滤器
/// </summary>
/// <remarks>
/// 作用域服务，经 <see cref="EntityFilterServiceCollectionExtensions.AddEntityFilter{TEntity, TFilter}"/> 登记，一个实体可以有多个。仓储的查找、列表、计数与更新、删除取行时施加，不满足的行视为不存在（RFC-0005「实体过滤器」，ADR-0367）
/// </remarks>
/// <typeparam name="TEntity">实体类型</typeparam>
[ApiLevel(Stability.Preview, "5.0")]
public interface IEntityFilter<TEntity>
    where TEntity : class
{
    /// <summary>
    /// 过滤器名
    /// </summary>
    /// <remarks>
    /// 不能为空白；同一个名字可以用在多个实体上，<see cref="EntityFilters.Suspend"/> 按它暂停
    /// </remarks>
    string Name { get; }

    /// <summary>
    /// 给出这次调用的条件
    /// </summary>
    /// <remarks>
    /// 一个作用域对每个实体类型只调用一次。返回失败时仓储抛出 <see cref="EntityFilterException"/>，Transaction 阶段以这个错误结束调用
    /// </remarks>
    /// <param name="context">作用域的服务与当前调用</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>这次调用能看到的行的条件；返回失败即拒绝整次读写</returns>
    ValueTask<Result<EntityFilterCriteria<TEntity>>> ResolveAsync(EntityFilterContext context, CancellationToken cancellationToken);
}
