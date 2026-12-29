// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Domain.Events;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Domain.Entities;

/// <summary>
/// 聚合根：一致性边界，领域事件的来源
/// </summary>
/// <typeparam name="TKey">标识类型</typeparam>
[ApiLevel(Stability.Stable, "5.0")]
public interface IAggregateRoot<out TKey> : IEntity<TKey>, IHasDomainEvents
    where TKey : notnull;
