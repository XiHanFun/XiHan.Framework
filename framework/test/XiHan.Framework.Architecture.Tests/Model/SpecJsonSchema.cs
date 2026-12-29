// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XiHan.Framework.Architecture.Tests.Model;

/// <summary>
/// 规范里的一份 JSON Schema，只认规范用到的关键字
/// </summary>
/// <remarks>
/// draft 2020-12 的子集，专门用来核对 <c>manifest.schema.json</c> 与 <c>app.schema.json</c>（ADR-0404）。装载时走遍整份 Schema：有不认识的关键字、关键字的值形状不对、正则编译不了、<c>$ref</c> 指不到定义，都当场失败，规范用了新关键字就在这里补上，不会悄悄漏判。
/// 内核的 <c>JsonSchemaValidator</c> 面向生成的契约，忽略不认识的关键字，也没有 <c>propertyNames</c> 与 <c>uniqueItems</c>，所以不用它
/// </remarks>
internal sealed class SpecJsonSchema
{
    /// <summary>
    /// 规范的 Schema 声明的方言
    /// </summary>
    private const string Dialect = "https://json-schema.org/draft/2020-12/schema";

    /// <summary>
    /// <c>$ref</c> 唯一认的写法的前缀
    /// </summary>
    private const string DefinitionPrefix = "#/$defs/";

    /// <summary>
    /// 根 Schema
    /// </summary>
    private readonly JsonElement _root;

    /// <summary>
    /// 已编译的 <c>pattern</c>，键为 Schema 里的原文
    /// </summary>
    private readonly Dictionary<string, Regex> _patterns = new(StringComparer.Ordinal);

    /// <summary>
    /// 核对并装载一份 Schema
    /// </summary>
    /// <param name="text">Schema 的 JSON 文本</param>
    /// <exception cref="InvalidOperationException">方言不对、用了不认识的关键字、关键字的值形状不对，或 <c>$ref</c> 指不到定义</exception>
    /// <exception cref="ArgumentException">有一个 <c>pattern</c> 不是合法的正则</exception>
    public SpecJsonSchema(string text)
    {
        using var document = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false });
        _root = document.RootElement.Clone();
        Require(_root.ValueKind == JsonValueKind.Object && _root.TryGetProperty("$schema", out var dialect) && dialect.ValueEquals(Dialect), "#", $"must declare '$schema' as '{Dialect}'");
        Compile(_root, "#");
    }

    /// <summary>
    /// 装载规范里的一份 Schema
    /// </summary>
    /// <param name="relative">相对规范根目录的路径</param>
    /// <returns>核对过的 Schema</returns>
    public static SpecJsonSchema Load(string relative) => new(File.ReadAllText(SpecDocuments.PathOf(relative)));

    /// <summary>
    /// 按 Schema 校验一个 JSON 值
    /// </summary>
    /// <param name="instance">要校验的值</param>
    /// <returns>第一处违规，写明位置与原因；合格为 <see langword="null"/></returns>
    public string? Validate(JsonElement instance) => Validate(_root, instance, "$");

    /// <summary>
    /// 核对一个子 Schema 的全部关键字，并递归到它包含的子 Schema
    /// </summary>
    /// <param name="schema">子 Schema</param>
    /// <param name="path">它在 Schema 里的位置，写进错误</param>
    private void Compile(JsonElement schema, string path)
    {
        Require(schema.ValueKind == JsonValueKind.Object, path, "must be an object");
        foreach (var keyword in schema.EnumerateObject())
        {
            var value = keyword.Value;
            var at = $"{path}/{keyword.Name}";
            switch (keyword.Name)
            {
                // 只作说明的关键字，不参与判定；default 可以是任何值
                case "$schema" or "$id" or "title" or "description":
                    Require(value.ValueKind == JsonValueKind.String, at, "must be a string");
                    break;
                case "default":
                    break;
                case "type":
                    Require(value.ValueKind == JsonValueKind.String && value.GetString() is "object" or "array" or "string" or "integer" or "boolean", at, "must be one of the supported types");
                    break;
                case "$ref":
                    Require(value.ValueKind == JsonValueKind.String && TryResolve(value.GetString()!, out _), at, $"must point to an existing '{DefinitionPrefix}<name>'");
                    break;
                case "pattern":
                    Require(value.ValueKind == JsonValueKind.String, at, "must be a string");
                    _patterns.TryAdd(value.GetString()!, new Regex(AnchorAtTheTrueEnd(value.GetString()!), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));
                    break;
                case "enum":
                    Require(value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0, at, "must be a non-empty array");
                    break;
                case "required":
                    Require(value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(static v => v.ValueKind == JsonValueKind.String), at, "must be an array of strings");
                    break;
                case "minLength" or "maxLength" or "minItems":
                    Require(value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count) && count >= 0, at, "must be a non-negative integer");
                    break;
                case "minimum" or "maximum":
                    Require(value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out _), at, "must be a number");
                    break;
                case "uniqueItems":
                    Require(value.ValueKind is JsonValueKind.True or JsonValueKind.False, at, "must be a boolean");
                    break;
                case "properties" or "$defs":
                    Require(value.ValueKind == JsonValueKind.Object, at, "must be an object");
                    foreach (var member in value.EnumerateObject())
                    {
                        Compile(member.Value, $"{at}/{member.Name}");
                    }

                    break;
                // 布尔 Schema 只认 additionalProperties: false
                case "additionalProperties" when value.ValueKind == JsonValueKind.False:
                    break;
                case "additionalProperties" or "propertyNames" or "items":
                    Compile(value, at);
                    break;
                default:
                    Require(false, at, "is not a keyword this checker supports; add it together with its rule");
                    break;
            }
        }
    }

    /// <summary>
    /// 按一个子 Schema 校验一个值
    /// </summary>
    /// <remarks>
    /// 各关键字只管自己适用的 JSON 类型，类型不符时由 <c>type</c> 报；<c>$ref</c> 与同级的关键字都要满足
    /// </remarks>
    /// <param name="schema">子 Schema</param>
    /// <param name="instance">要校验的值</param>
    /// <param name="path">值的位置，写进违规</param>
    /// <returns>第一处违规；合格为 <see langword="null"/></returns>
    private string? Validate(JsonElement schema, JsonElement instance, string path)
    {
        if (schema.TryGetProperty("$ref", out var reference) && TryResolve(reference.GetString()!, out var definition) && Validate(definition, instance, path) is { } referenced)
        {
            return referenced;
        }

        if (schema.TryGetProperty("type", out var type) && !HasType(instance, type.GetString()!))
        {
            return $"{path} must be of type '{type.GetString()}'.";
        }

        if (schema.TryGetProperty("enum", out var values) && !values.EnumerateArray().Any(value => JsonElement.DeepEquals(value, instance)))
        {
            return $"{path} must be one of {values.GetRawText()}.";
        }

        return instance.ValueKind switch
        {
            JsonValueKind.String => ValidateText(schema, instance.GetString()!, path),
            JsonValueKind.Number => ValidateNumber(schema, instance.GetDecimal(), path),
            JsonValueKind.Array => ValidateArray(schema, instance, path),
            JsonValueKind.Object => ValidateObject(schema, instance, path),
            _ => null,
        };
    }

    /// <summary>
    /// 校验字符串的长度与模式
    /// </summary>
    /// <param name="schema">子 Schema</param>
    /// <param name="text">字符串</param>
    /// <param name="path">值的位置</param>
    /// <returns>第一处违规；合格为 <see langword="null"/></returns>
    private string? ValidateText(JsonElement schema, string text, string path)
    {
        // 长度按 Unicode 标量计，不是 UTF-16 码元
        var length = text.EnumerateRunes().Count();
        if (schema.TryGetProperty("minLength", out var minimum) && length < minimum.GetInt32())
        {
            return $"{path} must have at least {minimum.GetInt32()} characters.";
        }

        if (schema.TryGetProperty("maxLength", out var maximum) && length > maximum.GetInt32())
        {
            return $"{path} must have at most {maximum.GetInt32()} characters.";
        }

        return schema.TryGetProperty("pattern", out var pattern) && !_patterns[pattern.GetString()!].IsMatch(text) ? $"{path} must match '{pattern.GetString()}'." : null;
    }

    /// <summary>
    /// 校验数的上下界
    /// </summary>
    /// <param name="schema">子 Schema</param>
    /// <param name="number">数</param>
    /// <param name="path">值的位置</param>
    /// <returns>第一处违规；合格为 <see langword="null"/></returns>
    private static string? ValidateNumber(JsonElement schema, decimal number, string path)
    {
        if (schema.TryGetProperty("minimum", out var minimum) && number < minimum.GetDecimal())
        {
            return $"{path} must be at least {minimum.GetRawText()}.";
        }

        return schema.TryGetProperty("maximum", out var maximum) && number > maximum.GetDecimal() ? $"{path} must be at most {maximum.GetRawText()}." : null;
    }

    /// <summary>
    /// 校验数组的项数、重复与各项
    /// </summary>
    /// <param name="schema">子 Schema</param>
    /// <param name="array">数组</param>
    /// <param name="path">值的位置</param>
    /// <returns>第一处违规；合格为 <see langword="null"/></returns>
    private string? ValidateArray(JsonElement schema, JsonElement array, string path)
    {
        var items = array.EnumerateArray().ToList();
        if (schema.TryGetProperty("minItems", out var minimum) && items.Count < minimum.GetInt32())
        {
            return $"{path} must have at least {minimum.GetInt32()} items.";
        }

        // 按 JSON 值比较，成员的次序不同也算重复
        if (schema.TryGetProperty("uniqueItems", out var unique) && unique.GetBoolean() && items.Where((item, index) => items.Take(index).Any(earlier => JsonElement.DeepEquals(earlier, item))).Any())
        {
            return $"{path} must not have duplicate items.";
        }

        return schema.TryGetProperty("items", out var each) ? items.Select((item, index) => Validate(each, item, $"{path}[{index}]")).FirstOrDefault(static violation => violation is not null) : null;
    }

    /// <summary>
    /// 校验对象的必填成员、成员名与各成员
    /// </summary>
    /// <param name="schema">子 Schema</param>
    /// <param name="instance">对象</param>
    /// <param name="path">值的位置</param>
    /// <returns>第一处违规；合格为 <see langword="null"/></returns>
    private string? ValidateObject(JsonElement schema, JsonElement instance, string path)
    {
        if (schema.TryGetProperty("required", out var required) && required.EnumerateArray().FirstOrDefault(name => !instance.TryGetProperty(name.GetString()!, out _)) is { ValueKind: JsonValueKind.String } missing)
        {
            return $"{path} must have the member '{missing.GetString()}'.";
        }

        var hasProperties = schema.TryGetProperty("properties", out var properties);
        var hasAdditional = schema.TryGetProperty("additionalProperties", out var additional);
        foreach (var member in instance.EnumerateObject())
        {
            var at = $"{path}.{member.Name}";
            if (schema.TryGetProperty("propertyNames", out var names) && Validate(names, JsonSerializer.SerializeToElement(member.Name), $"The name of {at}") is { } misnamed)
            {
                return misnamed;
            }

            // 列在 properties 里的按它自己的 Schema，其余归 additionalProperties 管
            if (hasProperties && properties.TryGetProperty(member.Name, out var known))
            {
                if (Validate(known, member.Value, at) is { } violation)
                {
                    return violation;
                }
            }
            else if (hasAdditional)
            {
                if (additional.ValueKind == JsonValueKind.False)
                {
                    return $"{at} is not a known member.";
                }

                if (Validate(additional, member.Value, at) is { } violation)
                {
                    return violation;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// 值是不是 <c>type</c> 说的类型
    /// </summary>
    /// <param name="instance">值</param>
    /// <param name="type">类型名，装载时已核对过取值</param>
    /// <returns><c>integer</c> 接受没有小数部分的数，<c>1.0</c> 也算</returns>
    private static bool HasType(JsonElement instance, string type) => type switch
    {
        "object" => instance.ValueKind == JsonValueKind.Object,
        "array" => instance.ValueKind == JsonValueKind.Array,
        "string" => instance.ValueKind == JsonValueKind.String,
        "boolean" => instance.ValueKind is JsonValueKind.True or JsonValueKind.False,
        _ => instance.ValueKind == JsonValueKind.Number && decimal.IsInteger(instance.GetDecimal()),
    };

    /// <summary>
    /// 找出 <c>$ref</c> 指向的定义
    /// </summary>
    /// <param name="reference"><c>$ref</c> 的值</param>
    /// <param name="definition">指向的子 Schema</param>
    /// <returns>写法认得且定义存在</returns>
    private bool TryResolve(string reference, out JsonElement definition)
    {
        definition = default;
        return reference.StartsWith(DefinitionPrefix, StringComparison.Ordinal)
            && _root.TryGetProperty("$defs", out var definitions)
            && definitions.TryGetProperty(reference[DefinitionPrefix.Length..], out definition);
    }

    /// <summary>
    /// 把 ECMA 正则里的 <c>$</c> 换成 .NET 的 <c>\z</c>
    /// </summary>
    /// <remarks>
    /// JSON Schema 的 <c>pattern</c> 是 ECMA 正则，<c>$</c> 只匹配末尾；.NET 的 <c>$</c> 在末尾的换行之前也算匹配，照搬会放行 <c>orders\n</c>。转义的与字符类里的 <c>$</c> 不动
    /// </remarks>
    /// <param name="pattern">Schema 里的模式</param>
    /// <returns>.NET 的模式</returns>
    private static string AnchorAtTheTrueEnd(string pattern)
    {
        var result = new StringBuilder(pattern.Length + 1);
        var inClass = false;
        for (var index = 0; index < pattern.Length; index++)
        {
            var c = pattern[index];
            // 转义连同它后面的一个字符原样留下
            if (c == '\\' && index + 1 < pattern.Length)
            {
                result.Append(c).Append(pattern[++index]);
                continue;
            }

            inClass = c == '[' || (inClass && c != ']');
            result.Append(c == '$' && !inClass ? @"\z" : c.ToString());
        }

        return result.ToString();
    }

    /// <summary>
    /// 核对 Schema 自身的一处写法
    /// </summary>
    /// <param name="condition">写法是否合格</param>
    /// <param name="path">在 Schema 里的位置</param>
    /// <param name="requirement">要求，接在位置后面成一句</param>
    /// <exception cref="InvalidOperationException">不合格</exception>
    private static void Require(bool condition, string path, string requirement)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"The schema member '{path}' {requirement}.");
        }
    }
}
