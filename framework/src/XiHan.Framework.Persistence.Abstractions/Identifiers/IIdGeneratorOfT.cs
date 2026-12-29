// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Identifiers;

/// <summary>
/// 标识生成器
/// </summary>
/// <typeparam name="TKey">标识类型</typeparam>
[ApiLevel(Stability.Stable, "5.0")]
public interface IIdGenerator<out TKey>
    where TKey : notnull
{
    /// <summary>
    /// 生成一个新标识
    /// </summary>
    /// <returns>新标识</returns>
    TKey NewId();
}
