// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Filters;

/// <summary>
/// 实体过滤器被暂停时的观察者
/// </summary>
/// <remarks>
/// <see cref="EntityFilters.Suspend"/> 每次暂停同步通知容器里的每个观察者，应用据此写审计（RFC-0005「实体过滤器」第 5 条）。观察者抛出的异常原样抛给暂停的调用方
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface IEntityFilterBypassObserver
{
    /// <summary>
    /// 过滤器被暂停
    /// </summary>
    /// <param name="bypass">暂停的过滤器、原因与当前调用</param>
    void OnSuspended(EntityFilterBypass bypass);
}
