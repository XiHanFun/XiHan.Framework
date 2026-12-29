// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Security.Abstractions.Conditions;

/// <summary>
/// 属性取值
/// </summary>
/// <remarks>
/// 元素是原始 CLR 值（字符串、数值、布尔、日期时间、<see cref="System.Net.IPAddress"/> 等），由求值器按登记的值种类转换；<see langword="null"/> 元素会被丢掉
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class ConditionAttributeValue
{
    /// <summary>
    /// 空元素列表
    /// </summary>
    private static readonly IReadOnlyList<object> _noValues = [];

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="state">取值状态</param>
    /// <param name="values">值元素；取不到或暂不可得时为空</param>
    private ConditionAttributeValue(ConditionAttributeValueState state, IReadOnlyList<object> values)
    {
        State = state;
        Values = values;
    }

    /// <summary>
    /// 取不到
    /// </summary>
    public static ConditionAttributeValue Missing { get; } = new(ConditionAttributeValueState.Missing, _noValues);

    /// <summary>
    /// 暂不可得
    /// </summary>
    public static ConditionAttributeValue Deferred { get; } = new(ConditionAttributeValueState.Deferred, _noValues);

    /// <summary>
    /// 取值状态
    /// </summary>
    public ConditionAttributeValueState State { get; }

    /// <summary>
    /// 值元素（单值属性至多一个）
    /// </summary>
    public IReadOnlyList<object> Values { get; }

    /// <summary>
    /// 有值
    /// </summary>
    /// <remarks>
    /// 非字符串的可枚举对象展开成多个元素；<paramref name="value"/> 为 <see langword="null"/> 时等同 <see cref="Missing"/>
    /// </remarks>
    /// <param name="value">原始值；为 <see langword="null"/> 时视为取不到</param>
    /// <returns>属性取值</returns>
    public static ConditionAttributeValue Of(object? value) => value switch
    {
        // 这里只决定展不展开，种类转换留给求值器；字符串虽可枚举但按一个值算
        null => Missing,
        string text => new ConditionAttributeValue(ConditionAttributeValueState.Present, [text]),
        IEnumerable items => new ConditionAttributeValue(ConditionAttributeValueState.Present, [.. items.Cast<object?>().Where(static item => item is not null).Select(static item => item!)]),
        _ => new ConditionAttributeValue(ConditionAttributeValueState.Present, [value]),
    };
}
