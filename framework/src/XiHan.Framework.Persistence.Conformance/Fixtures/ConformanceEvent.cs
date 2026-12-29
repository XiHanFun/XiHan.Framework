// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Domain.Events;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Conformance.Fixtures;

/// <summary>
/// 套件领域事件：带名字，由 <see cref="ConformanceOrder.Raise"/> 记录
/// </summary>
/// <param name="Name">事件名</param>
/// <param name="OccurredAt">发生时间</param>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record ConformanceEvent(string Name, DateTimeOffset OccurredAt) : IDomainEvent;
