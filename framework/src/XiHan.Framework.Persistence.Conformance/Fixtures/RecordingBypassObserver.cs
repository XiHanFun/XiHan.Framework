// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Concurrent;
using XiHan.Framework.Persistence.Abstractions.Filters;

namespace XiHan.Framework.Persistence.Conformance.Fixtures;

/// <summary>
/// 记下每次暂停的观察者
/// </summary>
/// <param name="log">单例的记录</param>
internal sealed class RecordingBypassObserver(ConcurrentQueue<EntityFilterBypass> log) : IEntityFilterBypassObserver
{
    /// <inheritdoc />
    public void OnSuspended(EntityFilterBypass bypass) => log.Enqueue(bypass);
}
