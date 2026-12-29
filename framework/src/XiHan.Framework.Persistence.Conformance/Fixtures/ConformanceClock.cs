// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Conformance.Fixtures;

/// <summary>
/// 套件用的可拨动时钟
/// </summary>
/// <param name="start">起始时刻</param>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class ConformanceClock(DateTimeOffset start) : TimeProvider
{
    /// <summary>
    /// 当前时刻
    /// </summary>
    /// <remarks>
    /// 只由 <see cref="Advance"/> 推进，不随真实时间流动
    /// </remarks>
    private DateTimeOffset _now = start;

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => _now;

    /// <summary>
    /// 前进
    /// </summary>
    /// <param name="by">往前拨多少</param>
    public void Advance(TimeSpan by) => _now += by;
}
