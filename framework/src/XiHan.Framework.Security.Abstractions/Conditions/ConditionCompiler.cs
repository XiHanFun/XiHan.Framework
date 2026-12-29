// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Security.Abstractions.Conditions;

/// <summary>
/// 条件编译器（无状态，线程安全）
/// </summary>
/// <remarks>
/// 编译是保存前的唯一关卡：属性要登记、运算符要配得上值种类、条件值要解析得了；错误一律是 <see cref="SecurityErrors.ConditionInvalid"/>，消息键说明具体原因。值语法：集合写 JSON 数组或以逗号（含全角逗号）、换行分隔，区间写 <c>a,b</c>、<c>[a,b]</c> 或 <c>{"min":a,"max":b}</c>，标量可写成 JSON 字符串（去掉引号）
/// </remarks>
/// <param name="registry">属性登记表</param>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class ConditionCompiler(IConditionAttributeRegistry registry) : IConditionCompiler
{
    /// <summary>
    /// 集合的分隔符：逗号、全角逗号与换行
    /// </summary>
    private static readonly char[] _listSeparators = [',', '，', '\n', '\r'];

    /// <summary>
    /// 区间的分隔符：逗号与全角逗号
    /// </summary>
    private static readonly char[] _rangeSeparators = [',', '，'];

    /// <summary>
    /// 属性登记表
    /// </summary>
    private readonly IConditionAttributeRegistry _registry = registry ?? throw new ArgumentNullException(nameof(registry));

    /// <inheritdoc />
    public CompiledConditionSet Compile(ConditionSet conditions, ConditionCompileOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        options ??= ConditionCompileOptions.Default;

        // 这一次编译专用的额外属性也建成登记表，查找时优先于全局登记表
        var additional = options.AdditionalAttributes.Count > 0 ? new ConditionAttributeRegistry(options.AdditionalAttributes) : null;
        var errors = new List<ConditionCompileError>();
        var groups = new List<CompiledConditionGroup>();
        // 逐组逐句编译；出错的子句照样留在结果里，错误另外汇总
        foreach (var group in conditions.Groups)
        {
            // 空组不限制任何东西：丢弃，不让它恒为命中
            if (group.Clauses.Count == 0)
            {
                continue;
            }

            var clauses = new List<CompiledConditionClause>(group.Clauses.Count);
            foreach (var clause in group.Clauses)
            {
                var compiled = CompileClause(clause, additional, options.TimeZone);
                // 记下是哪一句出错，调用方可以定位到条件行
                if (compiled.Error is { } error)
                {
                    errors.Add(new ConditionCompileError(clause.Key, clause.AttributeName, error));
                }

                clauses.Add(compiled);
            }

            groups.Add(new CompiledConditionGroup(group.Key, clauses));
        }

        return new CompiledConditionSet(groups, errors, options.TimeZone);
    }

    /// <summary>
    /// 编译一个子句
    /// </summary>
    /// <remarks>
    /// 解析属性（额外登记项优先），检查运算符搭配，按运算符把条件值解析成标量、集合或区间
    /// </remarks>
    /// <param name="clause">原始子句</param>
    /// <param name="additional">这次编译的额外登记表；没有时为 <see langword="null"/></param>
    /// <param name="timeZone">解释不带偏移的日期时间用的时区</param>
    /// <returns>编译后的子句；出错时带着错误，不抛异常</returns>
    private CompiledConditionClause CompileClause(ConditionClause clause, ConditionAttributeRegistry? additional, TimeZoneInfo timeZone)
    {
        // 第一步：检查子句本身；枚举外的数值与没写属性名都是错误
        if (!Enum.IsDefined(clause.Operator))
        {
            return new CompiledConditionClause(clause, null, Error.Validation(SecurityErrors.ConditionInvalid, SecurityMessages.ConditionOperatorUnsupported, MessageArguments.Of(("operator", (int)clause.Operator))));
        }

        if (string.IsNullOrWhiteSpace(clause.AttributeName))
        {
            return new CompiledConditionClause(clause, null, Error.Validation(SecurityErrors.ConditionInvalid, SecurityMessages.ConditionAttributeRequired));
        }

        // 第二步：解析属性，先查额外登记项，再查全局登记表
        ConditionAttributeResolution? resolution = null;
        if (additional is not null && additional.TryResolve(clause.AttributeName, out var additionalResolution))
        {
            resolution = additionalResolution;
        }
        else if (_registry.TryResolve(clause.AttributeName, out var registeredResolution))
        {
            resolution = registeredResolution;
        }

        // 两处都没登记：拼错的属性名在保存时就报出来，不留到求值时
        if (resolution is null)
        {
            return new CompiledConditionClause(clause, null, Error.Validation(SecurityErrors.ConditionInvalid, SecurityMessages.ConditionAttributeUnknown, MessageArguments.Of(("attribute", clause.AttributeName.Trim()))));
        }

        var descriptor = resolution.Descriptor;
        // 第三步：运算符与属性的值种类要搭配，比如字符串不能比大小
        if (!ConditionOperatorRules.IsAllowed(clause.Operator, descriptor))
        {
            var arguments = MessageArguments.Of(("operator", clause.Operator), ("kind", descriptor.Kind), ("attribute", resolution.CanonicalName));
            return new CompiledConditionClause(clause, resolution, descriptor.IsMultiValued
                ? Error.Validation(SecurityErrors.ConditionInvalid, SecurityMessages.ConditionOperatorMismatchMultiValued, arguments)
                : Error.Validation(SecurityErrors.ConditionInvalid, SecurityMessages.ConditionOperatorMismatch, arguments));
        }

        // 第四步：按运算符需要的形状解析条件值
        var raw = clause.Value?.Trim() ?? string.Empty;
        // 为空与不为空不需要条件值，写了也不看
        switch (clause.Operator)
        {
            case ConditionOperator.IsNull or ConditionOperator.IsNotNull:
                return new CompiledConditionClause(clause, resolution, null);

            case ConditionOperator.In or ConditionOperator.NotIn:
                return TryParseList(raw, descriptor.Kind, timeZone, out var items, out var listError)
                    ? new CompiledConditionClause(clause, resolution, null, items: items)
                    : new CompiledConditionClause(clause, resolution, listError);

            case ConditionOperator.Between:
                return TryParseRange(raw, descriptor.Kind, timeZone, out var range, out var rangeError)
                    ? new CompiledConditionClause(clause, resolution, null, range: range)
                    : new CompiledConditionClause(clause, resolution, rangeError);

            default:
                // 标量按属性的值种类解析；单值字符串的包含、开头、结尾在求值时按子串比较
                var text = UnquoteJsonString(raw);
                // 需要条件值却没写
                if (text.Length == 0)
                {
                    return new CompiledConditionClause(clause, resolution, Error.Validation(SecurityErrors.ConditionInvalid, SecurityMessages.ConditionValueRequired));
                }

                return ConditionValues.TryParseText(text, descriptor.Kind, timeZone, allowNetwork: false, out var scalar)
                    ? new CompiledConditionClause(clause, resolution, null, scalar: scalar)
                    : new CompiledConditionClause(clause, resolution, Error.Validation(SecurityErrors.ConditionInvalid, SecurityMessages.ConditionValueInvalid, MessageArguments.Of(("kind", descriptor.Kind), ("value", text))));
        }
    }

    /// <summary>
    /// 集合：JSON 数组或分隔文本，至少一个元素，每个元素按值种类解析（IP 可写网段）
    /// </summary>
    /// <param name="raw">条件值原文，已去掉首尾空白</param>
    /// <param name="kind">元素的值种类</param>
    /// <param name="timeZone">解释不带偏移的日期时间用的时区</param>
    /// <param name="items">解析出的元素；失败时为空</param>
    /// <param name="error">失败的原因；成功时为 <see langword="null"/></param>
    /// <returns>解析成功为真</returns>
    private static bool TryParseList(string raw, ConditionValueKind kind, TimeZoneInfo timeZone, out IReadOnlyList<object> items, out Error? error)
    {
        items = [];
        // JSON 数组写得不对，或含有对象、数组这类元素
        if (!TryReadElements(raw, _listSeparators, out var elements, out error))
        {
            return false;
        }

        // 一个元素也没有：多半是漏填，按错误处理
        if (elements.Count == 0)
        {
            error = Error.Validation(SecurityErrors.ConditionInvalid, SecurityMessages.ConditionListEmpty);
            return false;
        }

        var parsed = new List<object>(elements.Count);
        // 有一个元素解析不了就整体失败，不悄悄丢掉它
        foreach (var element in elements)
        {
            if (!ConditionValues.TryParseText(element, kind, timeZone, allowNetwork: kind == ConditionValueKind.IpAddress, out var value))
            {
                error = Error.Validation(SecurityErrors.ConditionInvalid, SecurityMessages.ConditionListElementInvalid, MessageArguments.Of(("kind", kind), ("element", element)));
                return false;
            }

            parsed.Add(value);
        }

        items = parsed;
        return true;
    }

    /// <summary>
    /// 区间
    /// </summary>
    /// <remarks>
    /// <c>{"min","max"}</c> 对象、JSON 数组或分隔文本，正好两个值；下限不得大于上限（时刻例外，表示跨零点）
    /// </remarks>
    /// <param name="raw">条件值原文，已去掉首尾空白</param>
    /// <param name="kind">两端的值种类</param>
    /// <param name="timeZone">解释不带偏移的日期时间用的时区</param>
    /// <param name="range">解析出的下限与上限，两端都含；失败时为默认值</param>
    /// <param name="error">失败的原因；成功时为 <see langword="null"/></param>
    /// <returns>解析成功为真</returns>
    private static bool TryParseRange(string raw, ConditionValueKind kind, TimeZoneInfo timeZone, out (object Min, object Max) range, out Error? error)
    {
        range = default;
        error = null;
        List<string> bounds;
        // 写成对象时按 min、max 两个键读，否则按数组或分隔文本读
        if (raw.StartsWith('{'))
        {
            // 不是合法 JSON，或缺了其中一个键
            if (!TryReadMinMax(raw, out bounds))
            {
                error = Error.Validation(SecurityErrors.ConditionInvalid, SecurityMessages.ConditionRangeObjectInvalid);
                return false;
            }
        }
        else if (!TryReadElements(raw, _rangeSeparators, out bounds, out error))
        {
            return false;
        }

        // 必须正好两个值；只写一端要改用大于或小于
        if (bounds.Count != 2)
        {
            error = Error.Validation(SecurityErrors.ConditionInvalid, SecurityMessages.ConditionRangeArity);
            return false;
        }

        // 有一端解析不成这个值种类
        if (!ConditionValues.TryParseText(bounds[0], kind, timeZone, allowNetwork: false, out var min) || !ConditionValues.TryParseText(bounds[1], kind, timeZone, allowNetwork: false, out var max))
        {
            error = Error.Validation(SecurityErrors.ConditionInvalid, SecurityMessages.ConditionRangeValueInvalid, MessageArguments.Of(("kind", kind), ("value", raw)));
            return false;
        }

        // 时刻允许下限大于上限，表示跨零点（如 22:00,06:00）
        if (kind != ConditionValueKind.TimeOfDay && ConditionValues.Compare(min, max, kind) > 0)
        {
            error = Error.Validation(SecurityErrors.ConditionInvalid, SecurityMessages.ConditionRangeReversed, MessageArguments.Of(("value", raw)));
            return false;
        }

        range = (min, max);
        return true;
    }

    /// <summary>
    /// 读集合元素
    /// </summary>
    /// <remarks>
    /// 以 <c>[</c> 开头按 JSON 数组读（元素只能是字符串、数字、布尔），否则按分隔符切分并去掉空项
    /// </remarks>
    /// <param name="raw">条件值原文，已去掉首尾空白</param>
    /// <param name="separators">不是 JSON 数组时用的分隔符</param>
    /// <param name="elements">读出的元素文本</param>
    /// <param name="error">失败的原因；成功时为 <see langword="null"/></param>
    /// <returns>读取成功为真；分隔文本总是成功，没有元素时列表为空</returns>
    private static bool TryReadElements(string raw, char[] separators, out List<string> elements, out Error? error)
    {
        elements = [];
        error = null;
        // 不以左方括号开头：按分隔文本读
        if (!raw.StartsWith('['))
        {
            elements = [.. raw.Split(separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
            return true;
        }

        try
        {
            using var document = JsonDocument.Parse(raw);
            // 逐个取文本，值种类由调用处再解析
            foreach (var element in document.RootElement.EnumerateArray())
            {
                // 元素是对象、数组或 null：不支持
                if (!TryReadScalar(element, out var text))
                {
                    error = Error.Validation(SecurityErrors.ConditionInvalid, SecurityMessages.ConditionListElementUnsupported, MessageArguments.Of(("element", element.GetRawText())));
                    return false;
                }

                elements.Add(text);
            }

            return true;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // 以左方括号开头但不是合法 JSON，或转义里有孤立的代理项：报错，不退回按分隔文本读
            error = Error.Validation(SecurityErrors.ConditionInvalid, SecurityMessages.ConditionListJsonInvalid, MessageArguments.Of(("reason", exception.Message)));
            return false;
        }
    }

    /// <summary>
    /// 读 <c>{"min":…,"max":…}</c>（键不区分大小写，值可以是字符串、数字或布尔）
    /// </summary>
    /// <param name="raw">条件值原文</param>
    /// <param name="bounds">读出的下限与上限文本；失败时为空</param>
    /// <returns>两个键都读到为真</returns>
    private static bool TryReadMinMax(string raw, out List<string> bounds)
    {
        bounds = [];
        try
        {
            using var document = JsonDocument.Parse(raw);
            // 不是 JSON 对象
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            string? min = null;
            string? max = null;
            // 只认 min 与 max，其余的键忽略；同名键后写的生效
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, "min", StringComparison.OrdinalIgnoreCase) && TryReadScalar(property.Value, out var minText))
                {
                    min = minText;
                }
                else if (string.Equals(property.Name, "max", StringComparison.OrdinalIgnoreCase) && TryReadScalar(property.Value, out var maxText))
                {
                    max = maxText;
                }
            }

            // 缺了一端，或它的值不是标量
            if (min is null || max is null)
            {
                return false;
            }

            bounds = [min, max];
            return true;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // 不是合法 JSON，或键与值的转义里有孤立的代理项，取不出文本
            return false;
        }
    }

    /// <summary>
    /// JSON 标量的文本
    /// </summary>
    /// <remarks>
    /// 字符串取值，数字与布尔取原文；其他类型不认
    /// </remarks>
    /// <param name="element">JSON 元素</param>
    /// <param name="text">元素的文本；不支持的类型为空串</param>
    /// <returns>是字符串、数字或布尔为真</returns>
    private static bool TryReadScalar(JsonElement element, out string text)
    {
        // 数字取原文，不经浮点转换，避免损失精度
        text = element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? string.Empty,
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => element.GetRawText(),
            _ => string.Empty,
        };
        return element.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False;
    }

    /// <summary>
    /// 写成 JSON 字符串的标量去掉引号并解开转义
    /// </summary>
    /// <remarks>
    /// 不是合法 JSON 字符串，或转义解不开时原样返回
    /// </remarks>
    /// <param name="raw">条件值原文，已去掉首尾空白</param>
    /// <returns>解开后的文本；不是 JSON 字符串时为原文</returns>
    private static string UnquoteJsonString(string raw)
    {
        // 两端没有引号：本来就是普通文本
        if (raw.Length < 2 || raw[0] != '"' || raw[^1] != '"')
        {
            return raw;
        }

        try
        {
            using var document = JsonDocument.Parse(raw);
            return (document.RootElement.GetString() ?? string.Empty).Trim();
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // 只是恰好带引号的普通文本，或转义里有孤立的代理项、解不开：原样使用
            return raw;
        }
    }
}
