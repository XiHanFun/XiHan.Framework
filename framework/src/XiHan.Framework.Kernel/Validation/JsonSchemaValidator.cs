// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Validation;

/// <summary>
/// 按操作契约的请求 JSON Schema校验载荷
/// </summary>
/// <remarks>
/// draft 2020-12 的子集，即 <c>Kernel.Generators</c> 产出的关键字。<c>type</c>（含 <c>[type, "null"]</c>）、<c>properties</c>、<c>required</c>、<c>additionalProperties</c>、<c>items</c>、<c>enum</c>、<c>const</c>、<c>anyOf</c> / <c>oneOf</c> / <c>allOf</c>、<c>$ref</c>（<c>#/$defs/…</c>）、<c>minimum</c> / <c>maximum</c> / <c>exclusiveMinimum</c> / <c>exclusiveMaximum</c>、<c>minLength</c> / <c>maxLength</c>、<c>pattern</c>、<c>minItems</c> / <c>maxItems</c>。其他关键字（<c>format</c>、<c>contentEncoding</c> 等）不断言。零反射，可 AOT。每条违规带英文原因与 <c>kernel.validation.*</c> 消息键及参数，宿主按调用方区域翻译成字段级错误
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class JsonSchemaValidator
{
    /// <summary>
    /// 一次校验最多记录的违规数
    /// </summary>
    /// <remarks>
    /// 超过即停止，避免恶意载荷制造海量诊断
    /// </remarks>
    public const int MaxViolations = 32;

    /// <summary>
    /// 嵌套深度上限（Schema 递归与载荷嵌套都受它约束）
    /// </summary>
    public const int MaxDepth = 64;

    /// <summary>
    /// <c>pattern</c> 的正则缓存容量
    /// </summary>
    /// <remarks>
    /// 超过后新模式每次现编译，不再缓存
    /// </remarks>
    private const int PatternCacheCapacity = 256;

    /// <summary>
    /// 单次正则匹配的超时
    /// </summary>
    /// <remarks>
    /// 模式来自应用的注解、输入来自调用方，超时是对灾难性回溯的保险
    /// </remarks>
    private static readonly TimeSpan _matchTimeout = TimeSpan.FromSeconds(1);

    /// <summary>
    /// <c>$ref</c> 的本地前缀
    /// </summary>
    private const string DefinitionsPrefix = "#/$defs/";

    /// <summary>
    /// 已编译的 <c>pattern</c> 正则，按模式文本缓存
    /// </summary>
    private static readonly ConcurrentDictionary<string, Regex> _patterns = new(StringComparer.Ordinal);

    /// <summary>
    /// 校验载荷
    /// </summary>
    /// <remarks>
    /// 返回违规列表，空表示通过。<paramref name="schema"/> 是 Schema 文档的根对象（<c>$ref</c> 相对它解析）
    /// </remarks>
    /// <param name="schema">Schema 文档的根对象</param>
    /// <param name="instance">要校验的载荷</param>
    /// <returns>违规列表，通过时为空</returns>
    public static IReadOnlyList<SchemaViolation> Validate(JsonElement schema, JsonElement instance)
    {
        var violations = new List<SchemaViolation>();
        Visit(schema, schema, instance, "$", 0, violations);
        return violations;
    }

    /// <summary>
    /// 校验一个节点
    /// </summary>
    /// <remarks>
    /// 先解析 <c>$ref</c>，再依次看类型、组合、枚举与各类约束；每个关键字只在实例类型匹配时生效（与 JSON Schema 语义一致）
    /// </remarks>
    /// <param name="root">Schema 文档的根对象，<c>$ref</c> 相对它解析</param>
    /// <param name="schema">当前节点的 Schema</param>
    /// <param name="instance">当前节点的值</param>
    /// <param name="path">当前节点的路径，写进违规</param>
    /// <param name="depth">已经下钻的层数，根为 0</param>
    /// <param name="violations">已收集的违规，新发现的追加进去</param>
    private static void Visit(JsonElement root, JsonElement schema, JsonElement instance, string path, int depth, List<SchemaViolation> violations)
    {
        // 违规数与深度都有上限：超限即停止，既不抛异常也不无限递归
        if (violations.Count >= MaxViolations)
        {
            return;
        }

        // 嵌套过深：记一条违规，不再往下走
        if (depth > MaxDepth)
        {
            violations.Add(Violation(path, KernelMessages.ValidationDepth, $"nesting deeper than {MaxDepth} levels is not accepted", ("max", MaxDepth)));
            return;
        }

        // 布尔 Schema：true 全部通过，false 全部拒绝
        if (schema.ValueKind == JsonValueKind.True)
        {
            return;
        }

        // false：这个位置不接受任何值
        if (schema.ValueKind == JsonValueKind.False)
        {
            violations.Add(Violation(path, KernelMessages.ValidationNotAllowed, "no value is allowed here"));
            return;
        }

        // 既不是布尔也不是对象：没有可执行的约束
        if (schema.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        // 有引用：先按引用到的 Schema 校验，再继续看同级的关键字
        if (schema.TryGetProperty("$ref", out var reference))
        {
            // 引用解析不到：记一条违规，这个节点不再往下看
            if (!TryResolve(root, reference, out var target))
            {
                var text = reference.GetString();
                violations.Add(Violation(path, KernelMessages.ValidationUnresolvedReference, $"schema reference '{text}' cannot be resolved", ("reference", text)));
                return;
            }

            Visit(root, target, instance, path, depth + 1, violations);
        }

        // 先看类型，它决定其余约束有没有意义
        if (schema.TryGetProperty("type", out var type) && !MatchesType(type, instance))
        {
            var expected = Describe(type);
            var actual = Kind(instance);
            violations.Add(Violation(path, KernelMessages.ValidationType, $"expected type {expected} but found {actual}", ("expected", expected), ("actual", actual)));
            // 类型不符时其余约束没有意义，避免同一位置堆叠多条
            return;
        }

        VisitComposition(root, schema, instance, path, depth, violations);
        VisitValue(schema, instance, path, violations);

        // 只有对象与数组要继续下钻，标量到这里就校验完了
        if (instance.ValueKind == JsonValueKind.Object)
        {
            VisitObject(root, schema, instance, path, depth, violations);
        }
        else if (instance.ValueKind == JsonValueKind.Array)
        {
            // 数组：看元素数，再逐个元素下钻
            VisitArray(root, schema, instance, path, depth, violations);
        }
    }

    /// <summary>
    /// <c>allOf</c> 全部满足
    /// </summary>
    /// <remarks>
    /// <c>anyOf</c> 至少一个；<c>oneOf</c> 恰好一个。候选的违规不逐条列出，只报组合本身
    /// </remarks>
    /// <param name="root">Schema 文档的根对象，<c>$ref</c> 相对它解析</param>
    /// <param name="schema">当前节点的 Schema</param>
    /// <param name="instance">当前节点的值</param>
    /// <param name="path">当前节点的路径，写进违规</param>
    /// <param name="depth">已经下钻的层数，根为 0</param>
    /// <param name="violations">已收集的违规，新发现的追加进去</param>
    private static void VisitComposition(JsonElement root, JsonElement schema, JsonElement instance, string path, int depth, List<SchemaViolation> violations)
    {
        // allOf：每个候选都要满足，各自的违规直接记进结果
        if (schema.TryGetProperty("allOf", out var allOf) && allOf.ValueKind == JsonValueKind.Array)
        {
            foreach (var candidate in allOf.EnumerateArray())
            {
                Visit(root, candidate, instance, path, depth + 1, violations);
            }
        }

        // anyOf：一个候选都不满足才算违规
        if (schema.TryGetProperty("anyOf", out var anyOf) && anyOf.ValueKind == JsonValueKind.Array && CountMatching(root, anyOf, instance, depth) == 0)
        {
            violations.Add(Violation(path, KernelMessages.ValidationAnyOf, "value matches none of the allowed schemas"));
        }

        // oneOf：满足的候选不是恰好一个就算违规
        if (schema.TryGetProperty("oneOf", out var oneOf) && oneOf.ValueKind == JsonValueKind.Array && CountMatching(root, oneOf, instance, depth) != 1)
        {
            violations.Add(Violation(path, KernelMessages.ValidationOneOf, "value must match exactly one of the allowed schemas"));
        }
    }

    /// <summary>
    /// 候选 Schema 里有几个接受该实例
    /// </summary>
    /// <param name="root">Schema 文档的根对象，<c>$ref</c> 相对它解析</param>
    /// <param name="candidates">候选 Schema 的数组</param>
    /// <param name="instance">当前节点的值</param>
    /// <param name="depth">已经下钻的层数，根为 0</param>
    /// <returns>接受该实例的候选数</returns>
    private static int CountMatching(JsonElement root, JsonElement candidates, JsonElement instance, int depth)
    {
        var matching = 0;
        // 每个候选用一份临时的违规列表试一遍，不影响真正的结果
        foreach (var candidate in candidates.EnumerateArray())
        {
            var scratch = new List<SchemaViolation>();
            Visit(root, candidate, instance, "$", depth + 1, scratch);
            // 没有违规，说明这个候选接受该实例
            if (scratch.Count == 0)
            {
                matching++;
            }
        }

        return matching;
    }

    /// <summary>
    /// 标量约束：<c>enum</c> / <c>const</c>、数值范围、字符串长度与模式
    /// </summary>
    /// <param name="schema">当前节点的 Schema</param>
    /// <param name="instance">当前节点的值</param>
    /// <param name="path">当前节点的路径，写进违规</param>
    /// <param name="violations">已收集的违规，新发现的追加进去</param>
    private static void VisitValue(JsonElement schema, JsonElement instance, string path, List<SchemaViolation> violations)
    {
        // enum：与列出的每一个值都不相等
        if (schema.TryGetProperty("enum", out var allowed) && allowed.ValueKind == JsonValueKind.Array && !allowed.EnumerateArray().Any(candidate => JsonElement.DeepEquals(candidate, instance)))
        {
            violations.Add(Violation(path, KernelMessages.ValidationEnum, "value is not one of the allowed values"));
        }

        // const：必须与指定的值完全相等
        if (schema.TryGetProperty("const", out var constant) && !JsonElement.DeepEquals(constant, instance))
        {
            var expected = constant.GetRawText();
            violations.Add(Violation(path, KernelMessages.ValidationConst, $"value must be {expected}", ("expected", expected)));
        }

        // 数值与字符串各有自己的约束，其他类型没有
        if (instance.ValueKind == JsonValueKind.Number)
        {
            VisitNumber(schema, instance, path, violations);
        }
        else if (instance.ValueKind == JsonValueKind.String)
        {
            // 字符串：看长度与模式
            VisitString(schema, instance, path, violations);
        }
    }

    /// <summary>
    /// 数值范围
    /// </summary>
    /// <remarks>
    /// Schema 与实例都按 decimal 比较，超出 decimal 的按 double
    /// </remarks>
    /// <param name="schema">当前节点的 Schema</param>
    /// <param name="instance">当前节点的值，是数值</param>
    /// <param name="path">当前节点的路径，写进违规</param>
    /// <param name="violations">已收集的违规，新发现的追加进去</param>
    private static void VisitNumber(JsonElement schema, JsonElement instance, string path, List<SchemaViolation> violations)
    {
        // minimum 与 maximum 含边界：等于界限算通过
        if (Bound(schema, "minimum") is { } minimum && Compare(instance, minimum) < 0)
        {
            violations.Add(Limit(path, KernelMessages.ValidationMinimum, "value must be >= ", minimum.GetRawText()));
        }

        if (Bound(schema, "maximum") is { } maximum && Compare(instance, maximum) > 0)
        {
            violations.Add(Limit(path, KernelMessages.ValidationMaximum, "value must be <= ", maximum.GetRawText()));
        }

        // exclusiveMinimum 与 exclusiveMaximum 不含边界：等于界限也算违规
        if (Bound(schema, "exclusiveMinimum") is { } exclusiveMinimum && Compare(instance, exclusiveMinimum) <= 0)
        {
            violations.Add(Limit(path, KernelMessages.ValidationExclusiveMinimum, "value must be > ", exclusiveMinimum.GetRawText()));
        }

        if (Bound(schema, "exclusiveMaximum") is { } exclusiveMaximum && Compare(instance, exclusiveMaximum) >= 0)
        {
            violations.Add(Limit(path, KernelMessages.ValidationExclusiveMaximum, "value must be < ", exclusiveMaximum.GetRawText()));
        }
    }

    /// <summary>
    /// 字符串长度（按 Unicode 标量计）与 <c>pattern</c>（ECMA 风格、不锚定）
    /// </summary>
    /// <param name="schema">当前节点的 Schema</param>
    /// <param name="instance">当前节点的值，是字符串</param>
    /// <param name="path">当前节点的路径，写进违规</param>
    /// <param name="violations">已收集的违规，新发现的追加进去</param>
    private static void VisitString(JsonElement schema, JsonElement instance, string path, List<SchemaViolation> violations)
    {
        var text = instance.GetString() ?? string.Empty;
        var length = Length(text);
        // 长度的下限与上限，没写的不检查
        if (Count(schema, "minLength") is { } minLength && length < minLength)
        {
            violations.Add(Limit(path, KernelMessages.ValidationMinLength, "length must be >= ", minLength));
        }

        if (Count(schema, "maxLength") is { } maxLength && length > maxLength)
        {
            violations.Add(Limit(path, KernelMessages.ValidationMaxLength, "length must be <= ", maxLength));
        }

        // pattern：没写或写成空串等于没有限制
        if (schema.TryGetProperty("pattern", out var pattern) && pattern.ValueKind == JsonValueKind.String && pattern.GetString() is { Length: > 0 } expression)
        {
            try
            {
                // 不要求整串匹配，文本里任意位置命中就算通过
                if (!PatternFor(expression).IsMatch(text))
                {
                    violations.Add(Violation(path, KernelMessages.ValidationPattern, $"value does not match pattern '{expression}'", ("pattern", expression)));
                }
            }
            catch (RegexMatchTimeoutException)
            {
                // 匹配太久被超时打断：按违规处理，不让特制的输入拖住调用
                violations.Add(Violation(path, KernelMessages.ValidationPatternTimeout, $"matching pattern '{expression}' timed out", ("pattern", expression)));
            }
            catch (ArgumentException)
            {
                // 契约里的模式不是合法正则：报告为违规，不让异常穿出去
                violations.Add(Violation(path, KernelMessages.ValidationPatternInvalid, $"pattern '{expression}' is not a valid regular expression", ("pattern", expression)));
            }
        }
    }

    /// <summary>
    /// 对象
    /// </summary>
    /// <remarks>
    /// <c>required</c>（违规挂在缺失属性自己的路径上，让字段级错误能落到字段）、<c>properties</c> 逐个下钻、<c>additionalProperties</c>（<see langword="false"/> 拒绝未声明的属性，Schema 则按它校验）
    /// </remarks>
    /// <param name="root">Schema 文档的根对象，<c>$ref</c> 相对它解析</param>
    /// <param name="schema">当前节点的 Schema</param>
    /// <param name="instance">当前节点的值，是对象</param>
    /// <param name="path">当前节点的路径，写进违规</param>
    /// <param name="depth">已经下钻的层数，根为 0</param>
    /// <param name="violations">已收集的违规，新发现的追加进去</param>
    private static void VisitObject(JsonElement root, JsonElement schema, JsonElement instance, string path, int depth, List<SchemaViolation> violations)
    {
        // 逐个检查必填属性，缺失的记在它自己的路径上
        if (schema.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.Array)
        {
            foreach (var name in required.EnumerateArray())
            {
                if (name.ValueKind == JsonValueKind.String && name.GetString() is { } member && !instance.TryGetProperty(member, out _))
                {
                    violations.Add(Violation(Child(path, member), KernelMessages.ValidationRequired, $"required property '{member}' is missing", ("name", member)));
                }
            }
        }

        var hasProperties = schema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object;
        var hasAdditional = schema.TryGetProperty("additionalProperties", out var additional);
        // 再逐个检查载荷里实际出现的属性
        foreach (var member in instance.EnumerateObject())
        {
            var memberPath = Child(path, member.Name);
            // 契约声明过的属性：按它自己的 Schema 校验
            if (hasProperties && properties.TryGetProperty(member.Name, out var propertySchema))
            {
                Visit(root, propertySchema, member.Value, memberPath, depth + 1, violations);
            }
            else if (hasAdditional)
            {
                // 没有声明过的属性：由 additionalProperties 决定拒绝还是校验
                if (additional.ValueKind == JsonValueKind.False)
                {
                    violations.Add(Violation(memberPath, KernelMessages.ValidationUndeclared, "property is not declared by the contract"));
                }
                else
                {
                    // 给的是 Schema：未声明的属性按它校验
                    Visit(root, additional, member.Value, memberPath, depth + 1, violations);
                }
            }
        }
    }

    /// <summary>
    /// 数组：元素数范围与 <c>items</c> 逐元素下钻
    /// </summary>
    /// <param name="root">Schema 文档的根对象，<c>$ref</c> 相对它解析</param>
    /// <param name="schema">当前节点的 Schema</param>
    /// <param name="instance">当前节点的值，是数组</param>
    /// <param name="path">当前节点的路径，写进违规</param>
    /// <param name="depth">已经下钻的层数，根为 0</param>
    /// <param name="violations">已收集的违规，新发现的追加进去</param>
    private static void VisitArray(JsonElement root, JsonElement schema, JsonElement instance, string path, int depth, List<SchemaViolation> violations)
    {
        var count = instance.GetArrayLength();
        // 元素数的下限与上限，没写的不检查
        if (Count(schema, "minItems") is { } minItems && count < minItems)
        {
            violations.Add(Violation(path, KernelMessages.ValidationMinItems, $"must have at least {minItems} items", ("limit", minItems)));
        }

        if (Count(schema, "maxItems") is { } maxItems && count > maxItems)
        {
            violations.Add(Violation(path, KernelMessages.ValidationMaxItems, $"must have at most {maxItems} items", ("limit", maxItems)));
        }

        // 每个元素都按 items 校验，路径带上下标
        if (schema.TryGetProperty("items", out var items))
        {
            var index = 0;
            foreach (var element in instance.EnumerateArray())
            {
                Visit(root, items, element, $"{path}[{index++}]", depth + 1, violations);
            }
        }
    }

    /// <summary>
    /// 构造带消息键与参数的违规
    /// </summary>
    /// <param name="path">违规所在的路径</param>
    /// <param name="messageKey">消息键，宿主据此翻译成调用方语言</param>
    /// <param name="reason">英文原因，不翻译时使用</param>
    /// <param name="arguments">消息模板的参数，没有时可不给</param>
    /// <returns>一条违规</returns>
    private static SchemaViolation Violation(string path, string messageKey, string reason, params ReadOnlySpan<(string Name, object? Value)> arguments)
        => new(path, reason) { MessageKey = messageKey, Arguments = arguments.Length == 0 ? null : MessageArguments.Of(arguments) };

    /// <summary>
    /// 带单个 <c>limit</c> 参数的违规：原因 = 前缀 + 界限
    /// </summary>
    /// <param name="path">违规所在的路径</param>
    /// <param name="messageKey">消息键，宿主据此翻译成调用方语言</param>
    /// <param name="prefix">英文原因里界限之前的部分</param>
    /// <param name="limit">界限，也是消息模板的参数</param>
    /// <returns>一条违规</returns>
    private static SchemaViolation Limit(string path, string messageKey, string prefix, object limit)
        => new(path, prefix + limit) { MessageKey = messageKey, Arguments = MessageArguments.Of(("limit", limit)) };

    /// <summary>
    /// 解析本地 <c>$ref</c>（只支持 <c>#/$defs/名字</c>）
    /// </summary>
    /// <param name="root">Schema 文档的根对象</param>
    /// <param name="reference"><c>$ref</c> 关键字的值</param>
    /// <param name="target">引用指向的 Schema；解析不到时为默认值</param>
    /// <returns>解析到为真</returns>
    private static bool TryResolve(JsonElement root, JsonElement reference, out JsonElement target)
    {
        target = default;
        var text = reference.ValueKind == JsonValueKind.String ? reference.GetString() : null;
        // 前缀不对、没有 $defs 或没有这个名字，都算解析不到
        return text is not null
            && text.StartsWith(DefinitionsPrefix, StringComparison.Ordinal)
            && root.TryGetProperty("$defs", out var definitions)
            && definitions.ValueKind == JsonValueKind.Object
            && definitions.TryGetProperty(text[DefinitionsPrefix.Length..], out target);
    }

    /// <summary>
    /// 实例是否满足 <c>type</c>（单个名字或名字数组）
    /// </summary>
    /// <param name="type"><c>type</c> 关键字的值</param>
    /// <param name="instance">当前节点的值</param>
    /// <returns>类型相符为真</returns>
    private static bool MatchesType(JsonElement type, JsonElement instance)
    {
        // 写的是单个名字
        if (type.ValueKind == JsonValueKind.String)
        {
            return MatchesType(type.GetString(), instance);
        }

        // 写的是名字数组：符合其中一个即可
        return type.ValueKind == JsonValueKind.Array && type.EnumerateArray().Any(candidate => candidate.ValueKind == JsonValueKind.String && MatchesType(candidate.GetString(), instance));
    }

    /// <summary>
    /// 单个类型名的判定
    /// </summary>
    /// <remarks>
    /// <c>integer</c> 接受没有小数部分的数（<c>1.0</c> 也算）
    /// </remarks>
    /// <param name="name">类型名</param>
    /// <param name="instance">当前节点的值</param>
    /// <returns>类型相符为真；不认识的类型名为假</returns>
    private static bool MatchesType(string? name, JsonElement instance) => name switch
    {
        "null" => instance.ValueKind == JsonValueKind.Null,
        "boolean" => instance.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "string" => instance.ValueKind == JsonValueKind.String,
        "number" => instance.ValueKind == JsonValueKind.Number,
        // 先按 64 位整数读，读不进再看小数部分是否为零
        "integer" => instance.ValueKind == JsonValueKind.Number && (instance.TryGetInt64(out _) || (instance.TryGetDecimal(out var value) && decimal.Truncate(value) == value)),
        "object" => instance.ValueKind == JsonValueKind.Object,
        "array" => instance.ValueKind == JsonValueKind.Array,
        _ => false,
    };

    /// <summary>
    /// 比较实例与边界：两者都能表示为 decimal 时按 decimal，否则按 double
    /// </summary>
    /// <param name="instance">当前节点的值，是数值</param>
    /// <param name="bound">边界，是数值</param>
    /// <returns>小于边界为负，相等为零，大于边界为正</returns>
    private static int Compare(JsonElement instance, JsonElement bound)
    {
        // 两边都放得进 decimal：精确比较
        if (instance.TryGetDecimal(out var left) && bound.TryGetDecimal(out var right))
        {
            return left.CompareTo(right);
        }

        // 有一边放不进 decimal：改用 double，精度低一些
        return instance.GetDouble().CompareTo(bound.GetDouble());
    }

    /// <summary>
    /// 读数值边界关键字
    /// </summary>
    /// <remarks>
    /// 不是数字视为没有
    /// </remarks>
    /// <param name="schema">当前节点的 Schema</param>
    /// <param name="keyword">关键字名</param>
    /// <returns>边界；没有写或不是数字时为 <see langword="null"/></returns>
    private static JsonElement? Bound(JsonElement schema, string keyword)
        => schema.TryGetProperty(keyword, out var value) && value.ValueKind == JsonValueKind.Number ? value : null;

    /// <summary>
    /// 读非负整数关键字（长度与元素数）
    /// </summary>
    /// <remarks>
    /// 不是非负整数视为没有
    /// </remarks>
    /// <param name="schema">当前节点的 Schema</param>
    /// <param name="keyword">关键字名</param>
    /// <returns>上限或下限；没有写或不是非负整数时为 <see langword="null"/></returns>
    private static long? Count(JsonElement schema, string keyword)
        => schema.TryGetProperty(keyword, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var count) && count >= 0 ? count : null;

    /// <summary>
    /// 取（或编译并缓存）<c>pattern</c> 的正则
    /// </summary>
    /// <remarks>
    /// 缓存满后不再加入，避免无界增长
    /// </remarks>
    /// <param name="pattern">正则文本</param>
    /// <returns>带匹配超时的正则；文本不是合法正则时抛出</returns>
    private static Regex PatternFor(string pattern)
    {
        // 编译过的直接用
        if (_patterns.TryGetValue(pattern, out var cached))
        {
            return cached;
        }

        var regex = new Regex(pattern, RegexOptions.None, _matchTimeout);
        // 缓存还有空位才存；满了照样能用，只是下次要重新编译
        if (_patterns.Count < PatternCacheCapacity)
        {
            _patterns.TryAdd(pattern, regex);
        }

        return regex;
    }

    /// <summary>
    /// 按 Unicode 标量计长度（JSON Schema 的 <c>minLength</c> / <c>maxLength</c> 语义）
    /// </summary>
    /// <remarks>
    /// 代理对算一个字符
    /// </remarks>
    /// <param name="text">文本</param>
    /// <returns>Unicode 标量个数</returns>
    private static int Length(string text)
    {
        var length = 0;
        foreach (var _ in text.EnumerateRunes())
        {
            length++;
        }

        return length;
    }

    /// <summary>
    /// 子属性的路径：名字只含字母数字下划线时用点，否则用括号加引号
    /// </summary>
    /// <param name="path">父节点的路径</param>
    /// <param name="name">属性名</param>
    /// <returns>子属性的路径</returns>
    private static string Child(string path, string name)
        => name.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_') ? $"{path}.{name}" : $"{path}['{name}']";

    /// <summary>
    /// 把 <c>type</c> 关键字描述成 <c>'integer'</c> 或 <c>'string' or 'null'</c>
    /// </summary>
    /// <param name="type"><c>type</c> 关键字的值</param>
    /// <returns>写进违规原因的类型描述</returns>
    private static string Describe(JsonElement type)
        => type.ValueKind == JsonValueKind.String
            ? $"'{type.GetString()}'"
            : string.Join(" or ", type.EnumerateArray().Select(static t => $"'{t.GetString()}'"));

    /// <summary>
    /// 实例的 JSON 种类名
    /// </summary>
    /// <param name="instance">当前节点的值</param>
    /// <returns>与 <c>type</c> 关键字同一套名字</returns>
    private static string Kind(JsonElement instance) => instance.ValueKind switch
    {
        JsonValueKind.Object => "object",
        JsonValueKind.Array => "array",
        JsonValueKind.String => "string",
        JsonValueKind.Number => "number",
        // 两个布尔值在 JSON Schema 里是同一种类型
        JsonValueKind.True or JsonValueKind.False => "boolean",
        JsonValueKind.Null => "null",
        _ => instance.ValueKind.ToString().ToLowerInvariant(),
    };
}
