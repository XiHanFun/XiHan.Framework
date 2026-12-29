// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Security.Abstractions.Conditions;

/// <summary>
/// 条件求值器（无状态，线程安全）
/// </summary>
/// <remarks>
/// 多值属性按"任一元素"判定（等于、比大小、包含、在集合中、在范围内、开头、结尾），否定运算符按"没有元素"判定；字符串比较不区分大小写。为空 / 不为空把取不到、空列表与全是空白的字符串当空，可以取反；其余运算符遇到取不到的属性为无法判定，取反不翻转
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class ConditionEvaluator : IConditionEvaluator
{
    /// <summary>
    /// 不带说明的命中结果
    /// </summary>
    private static readonly ConditionEvaluationResult _matched = new(ConditionOutcome.Matched, []);

    /// <summary>
    /// 不带说明的不命中结果
    /// </summary>
    private static readonly ConditionEvaluationResult _notMatched = new(ConditionOutcome.NotMatched, []);

    /// <summary>
    /// 不带说明的待定结果
    /// </summary>
    private static readonly ConditionEvaluationResult _pending = new(ConditionOutcome.Pending, []);

    /// <inheritdoc />
    public async ValueTask<ConditionEvaluationResult> EvaluateAsync(CompiledConditionSet conditions, IConditionAttributeSource source, bool explain, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        // 没有条件就是不限制：恒为命中
        if (conditions.IsEmpty)
        {
            return _matched;
        }

        // 组间是「或」：任一组命中即命中；没有命中但有组待定，结果就是待定
        var anyPending = false;
        var anyMatched = false;
        var groupEvaluations = explain ? new List<ConditionGroupEvaluation>(conditions.Groups.Count) : null;
        foreach (var group in conditions.Groups)
        {
            var (outcome, clauses) = await EvaluateGroupAsync(group, conditions.TimeZone, source, explain, cancellationToken).ConfigureAwait(false);
            groupEvaluations?.Add(new ConditionGroupEvaluation(group.Key, outcome, clauses));
            // 有一组命中就有了结论；要求说明时继续算完其余各组
            if (outcome == ConditionOutcome.Matched)
            {
                anyMatched = true;
                if (!explain)
                {
                    return _matched;
                }
            }
            else if (outcome == ConditionOutcome.Pending)
            {
                // 这组还缺属性值：先记下，看后面有没有能命中的组
                anyPending = true;
            }
        }

        // 命中优先于待定，待定优先于不命中
        var setOutcome = anyMatched ? ConditionOutcome.Matched : anyPending ? ConditionOutcome.Pending : ConditionOutcome.NotMatched;
        // 不要说明：用共享的结果对象；命中的情况在循环里已经返回
        if (groupEvaluations is null)
        {
            return setOutcome == ConditionOutcome.Pending ? _pending : _notMatched;
        }

        return new ConditionEvaluationResult(setOutcome, groupEvaluations);
    }

    /// <summary>
    /// 组内且
    /// </summary>
    /// <remarks>
    /// 任一子句不命中或无法判定即不命中（不要说明时立即返回），否则任一待定即待定，否则命中
    /// </remarks>
    /// <param name="group">编译后的组</param>
    /// <param name="timeZone">折算日期与时刻用的时区</param>
    /// <param name="source">属性来源</param>
    /// <param name="explain">是否需要逐条说明</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>组的结果与各子句的说明；不要说明时说明为空</returns>
    private static async ValueTask<(ConditionOutcome Outcome, IReadOnlyList<ConditionClauseEvaluation> Clauses)> EvaluateGroupAsync(CompiledConditionGroup group, TimeZoneInfo timeZone, IConditionAttributeSource source, bool explain, CancellationToken cancellationToken)
    {
        var anyPending = false;
        var failed = false;
        var clauseEvaluations = explain ? new List<ConditionClauseEvaluation>(group.Clauses.Count) : null;
        // 逐句求值；不命中即可下结论，待定还要看后面的子句
        foreach (var clause in group.Clauses)
        {
            var evaluation = await EvaluateClauseAsync(clause, timeZone, source, explain, cancellationToken).ConfigureAwait(false);
            clauseEvaluations?.Add(evaluation);
            // 无法判定按不命中算：条件写坏了或属性缺失时不能当作满足
            switch (evaluation.Outcome)
            {
                case ConditionOutcome.NotMatched or ConditionOutcome.Indeterminate:
                    failed = true;
                    // 不要说明时到此为止，剩下的子句不再取属性
                    if (!explain)
                    {
                        return (ConditionOutcome.NotMatched, []);
                    }

                    break;
                case ConditionOutcome.Pending:
                    anyPending = true;
                    break;
            }
        }

        // 不命中优先于待定：缺的属性取到了也改变不了结果
        var outcome = failed ? ConditionOutcome.NotMatched : anyPending ? ConditionOutcome.Pending : ConditionOutcome.Matched;
        return (outcome, clauseEvaluations ?? (IReadOnlyList<ConditionClauseEvaluation>)[]);
    }

    /// <summary>
    /// 一个子句
    /// </summary>
    /// <remarks>
    /// 编译出错为无法判定；取属性值，暂不可得为待定；为空 / 不为空直接判定；其余先把属性值转成值种类再运算
    /// </remarks>
    /// <param name="clause">编译后的子句</param>
    /// <param name="timeZone">折算日期与时刻用的时区</param>
    /// <param name="source">属性来源</param>
    /// <param name="explain">是否需要说明用的属性值</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>子句的结果，无法判定或待定时带原因</returns>
    private static async ValueTask<ConditionClauseEvaluation> EvaluateClauseAsync(CompiledConditionClause clause, TimeZoneInfo timeZone, IConditionAttributeSource source, bool explain, CancellationToken cancellationToken)
    {
        // 第一步：排除编译时就出错的子句
        if (clause.Error is not null || clause.Resolution is null)
        {
            // 没有登记的属性在编译时就记了错误，所以这里一定有错误
            return Describe(clause, ConditionOutcome.Indeterminate, [], clause.Error, explain);
        }

        // 第二步：取属性值
        var descriptor = clause.Resolution.Descriptor;
        var canonicalName = clause.Resolution.CanonicalName;
        var value = await source.GetAsync(canonicalName, cancellationToken).ConfigureAwait(false);
        // 来源说暂时还拿不到：待定，等拿到后再算一次
        if (value.State == ConditionAttributeValueState.Deferred)
        {
            return Describe(clause, ConditionOutcome.Pending, [], Error.Unavailable(SecurityErrors.ConditionAttributePending, SecurityMessages.ConditionAttributePending, MessageArguments.Of(("attribute", canonicalName))), explain);
        }

        // 第三步：为空与不为空只看有没有值，取不到也是一种答案
        var @operator = clause.Source.Operator;
        if (@operator is ConditionOperator.IsNull or ConditionOperator.IsNotNull)
        {
            // 取不到、没有元素、全是空白字符串都算空
            var isEmpty = value.State == ConditionAttributeValueState.Missing
                || value.Values.Count == 0
                || value.Values.All(static item => item is string text && string.IsNullOrWhiteSpace(text));
            var isNullResult = @operator == ConditionOperator.IsNull ? isEmpty : !isEmpty;
            return Describe(clause, ToOutcome(isNullResult, clause.Source.IsNegated), value.Values, null, explain);
        }

        // 其余运算符必须有值才能比：取不到属性时无法判定；多值属性可以是空列表
        if (value.State == ConditionAttributeValueState.Missing || (!descriptor.IsMultiValued && value.Values.Count == 0))
        {
            return Describe(clause, ConditionOutcome.Indeterminate, [], Error.NotFound(SecurityErrors.ConditionAttributeMissing, SecurityMessages.ConditionAttributeMissing, MessageArguments.Of(("attribute", canonicalName))), explain);
        }

        // 第四步：把每个元素转成登记的值种类
        var elements = new List<object>(value.Values.Count);
        foreach (var raw in value.Values)
        {
            // 属性的实际类型与登记的种类对不上：无法判定，原因里带上这个值
            if (!ConditionValues.TryConvertAttribute(raw, descriptor.Kind, timeZone, out var converted))
            {
                var invalid = Error.Validation(SecurityErrors.ConditionAttributeInvalid, SecurityMessages.ConditionAttributeInvalid, MessageArguments.Of(("attribute", canonicalName), ("kind", descriptor.Kind), ("value", ConditionValues.Format(raw))));
                return Describe(clause, ConditionOutcome.Indeterminate, value.Values, invalid, explain);
            }

            elements.Add(converted);
        }

        // 第五步：运算，再按子句的取反标记翻转
        return Describe(clause, ToOutcome(Apply(@operator, descriptor, clause, elements), clause.Source.IsNegated), elements, null, explain);
    }

    /// <summary>
    /// 运算：多值按任一元素，否定运算符按没有元素
    /// </summary>
    /// <param name="operator">运算符</param>
    /// <param name="descriptor">属性登记项</param>
    /// <param name="clause">编译后的子句，条件值从这里取</param>
    /// <param name="elements">已转成值种类的属性元素</param>
    /// <returns>运算结果，还没有应用取反</returns>
    private static bool Apply(ConditionOperator @operator, ConditionAttributeDescriptor descriptor, CompiledConditionClause clause, List<object> elements)
    {
        var kind = descriptor.Kind;
        // 编译时已按运算符备好对应形状的条件值，这里直接取用
        return @operator switch
        {
            ConditionOperator.Equals => elements.Exists(element => ConditionValues.AreEqual(element, clause.Scalar!, kind)),
            ConditionOperator.NotEquals => !elements.Exists(element => ConditionValues.AreEqual(element, clause.Scalar!, kind)),
            ConditionOperator.GreaterThan => elements.Exists(element => ConditionValues.Compare(element, clause.Scalar!, kind) > 0),
            ConditionOperator.GreaterThanOrEquals => elements.Exists(element => ConditionValues.Compare(element, clause.Scalar!, kind) >= 0),
            ConditionOperator.LessThan => elements.Exists(element => ConditionValues.Compare(element, clause.Scalar!, kind) < 0),
            ConditionOperator.LessThanOrEquals => elements.Exists(element => ConditionValues.Compare(element, clause.Scalar!, kind) <= 0),
            ConditionOperator.Contains => Contains(descriptor, clause, elements),
            ConditionOperator.NotContains => !Contains(descriptor, clause, elements),
            ConditionOperator.In => elements.Exists(element => clause.Items!.Any(item => ConditionValues.AreEqual(element, item, kind))),
            ConditionOperator.NotIn => !elements.Exists(element => clause.Items!.Any(item => ConditionValues.AreEqual(element, item, kind))),
            ConditionOperator.Between => elements.Exists(element => InRange(element, clause.Range!.Value.Min, clause.Range!.Value.Max, kind)),
            ConditionOperator.StartsWith => elements.Exists(element => ((string)element).StartsWith((string)clause.Scalar!, StringComparison.OrdinalIgnoreCase)),
            ConditionOperator.EndsWith => elements.Exists(element => ((string)element).EndsWith((string)clause.Scalar!, StringComparison.OrdinalIgnoreCase)),
            _ => throw new InvalidOperationException($"Condition operator '{@operator}' is not supported."),
        };
    }

    /// <summary>
    /// 包含：多值属性为列表含该值，单值字符串为子串（不区分大小写）
    /// </summary>
    /// <param name="descriptor">属性登记项</param>
    /// <param name="clause">编译后的子句</param>
    /// <param name="elements">已转成值种类的属性元素</param>
    /// <returns>包含为真</returns>
    private static bool Contains(ConditionAttributeDescriptor descriptor, CompiledConditionClause clause, List<object> elements)
        => descriptor.IsMultiValued
            ? elements.Exists(element => ConditionValues.AreEqual(element, clause.Scalar!, descriptor.Kind))
            : elements.Exists(element => ((string)element).Contains((string)clause.Scalar!, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 闭区间
    /// </summary>
    /// <remarks>
    /// 时刻的下限大于上限表示跨零点（落在下限之后或上限之前）
    /// </remarks>
    /// <param name="value">属性元素</param>
    /// <param name="min">下限，含</param>
    /// <param name="max">上限，含</param>
    /// <param name="kind">值种类</param>
    /// <returns>落在区间内为真</returns>
    private static bool InRange(object value, object min, object max, ConditionValueKind kind)
    {
        // 下限大于上限只会是跨零点的时刻区间：其他种类在编译时已被拒绝
        if (ConditionValues.Compare(min, max, kind) > 0)
        {
            return ConditionValues.Compare(value, min, kind) >= 0 || ConditionValues.Compare(value, max, kind) <= 0;
        }

        return ConditionValues.Compare(value, min, kind) >= 0 && ConditionValues.Compare(value, max, kind) <= 0;
    }

    /// <summary>
    /// 运算结果加取反：只翻转命中与不命中
    /// </summary>
    /// <param name="result">运算结果</param>
    /// <param name="isNegated">子句是否取反</param>
    /// <returns>命中或不命中</returns>
    private static ConditionOutcome ToOutcome(bool result, bool isNegated) => result != isNegated ? ConditionOutcome.Matched : ConditionOutcome.NotMatched;

    /// <summary>
    /// 子句说明
    /// </summary>
    /// <remarks>
    /// 不要说明时不格式化属性值
    /// </remarks>
    /// <param name="clause">编译后的子句</param>
    /// <param name="outcome">子句的结果</param>
    /// <param name="values">取到的属性值；没有时为空</param>
    /// <param name="reason">无法判定或待定的原因；没有时为 <see langword="null"/></param>
    /// <param name="explain">是否需要说明用的属性值</param>
    /// <returns>子句的求值说明</returns>
    private static ConditionClauseEvaluation Describe(CompiledConditionClause clause, ConditionOutcome outcome, IReadOnlyList<object> values, Error? reason, bool explain)
        => new(
            clause.Source.Key,
            clause.Source.AttributeName,
            clause.Resolution?.CanonicalName,
            clause.Source.Operator,
            clause.Source.IsNegated,
            clause.Source.Value,
            outcome,
            explain ? [.. values.Select(ConditionValues.Format)] : [],
            reason);
}
