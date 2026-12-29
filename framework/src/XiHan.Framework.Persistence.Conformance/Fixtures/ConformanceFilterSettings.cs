// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Persistence.Conformance.Fixtures;

/// <summary>
/// 套件实体过滤器的开关
/// </summary>
/// <remarks>
/// 单例；用例在调用之间改它，过滤器在下一个作用域里按它给出条件（ADR-0367）
/// </remarks>
internal sealed class ConformanceFilterSettings
{
    /// <summary>
    /// 金额过滤器给出什么
    /// </summary>
    public ConformanceFilterMode Amount { get; set; } = ConformanceFilterMode.Unrestricted;

    /// <summary>
    /// 金额过滤器放行的最大金额
    /// </summary>
    public int MaxAmount { get; set; } = int.MaxValue;

    /// <summary>
    /// 名称过滤器是否隐藏名为 <c>hidden</c> 的订单
    /// </summary>
    public bool HideNamedHidden { get; set; }
}
