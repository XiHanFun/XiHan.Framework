// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text.Json;
using XiHan.Framework.Testing.Workspace;

namespace XiHan.Framework.Primitives.Tests.Messages;

/// <summary>
/// 回放 <c>message-templates.json</c>：消息键文法、宽松与严格格式化、<see cref="MessageTemplate.Describe(string, IReadOnlyDictionary{string, object?}?)"/>
/// </summary>
/// <remarks>
/// 各语言 SDK 回放同一份向量（RFC-0010「模板」，ADR-0233）；参考实现在不变文化下必须给出同样的结果
/// </remarks>
public sealed class MessageTemplateVectorTests
{
    /// <summary>
    /// 向量文件的内容
    /// </summary>
    private static readonly TemplateVectors _vectors = SpecVectors.Read<TemplateVectors>("primitives", "message-templates.json");

    [Fact]
    public void IsValidKey_MatchesConformanceVectors()
    {
        Assert.NotEmpty(_vectors.Keys.Valid);
        Assert.All(_vectors.Keys.Valid, key => Assert.True(MessageTemplate.IsValidKey(key), key));
        Assert.All(_vectors.Keys.Invalid, key => Assert.False(MessageTemplate.IsValidKey(key), key));
    }

    [Fact]
    public void FormatAndTryFormat_MatchConformanceVectors()
    {
        var failures = new List<string>();
        foreach (var vector in _vectors.Format)
        {
            var arguments = ToArguments(vector.Arguments);
            // 区域只决定小数点与分组符（RFC-0010「模板」，ADR-0236）；没有时按不变文化
            var culture = vector.Locale is { } locale ? CultureInfo.GetCultureInfo(locale) : CultureInfo.InvariantCulture;
            string lenient;
            try
            {
                lenient = MessageTemplate.Format(vector.Template, arguments, culture);
            }
            catch (FormatException exception)
            {
                // 逐项收集，一次列出全部不符的向量
                failures.Add($"{vector.Name}: {exception.Message}");
                continue;
            }

            if (lenient != vector.Lenient)
            {
                failures.Add($"{vector.Name}: lenient '{lenient}', expected '{vector.Lenient}'");
            }

            var strict = MessageTemplate.TryFormat(vector.Template, arguments, culture, out var text) ? text : null;
            if (strict != vector.Strict)
            {
                failures.Add($"{vector.Name}: strict '{strict ?? "<failed>"}', expected '{vector.Strict ?? "<failed>"}'");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void Describe_MatchesConformanceVectors()
    {
        Assert.NotEmpty(_vectors.Describe);
        Assert.All(_vectors.Describe, vector => Assert.Equal(vector.Text, MessageTemplate.Describe(vector.Key, ToArguments(vector.Arguments))));
    }

    /// <summary>
    /// 把向量里的 JSON 参数转成模板参数
    /// </summary>
    /// <remarks>
    /// <c>null</c> 表示没有参数；整数写法且在 64 位范围内的数字为 <see cref="long"/>，其余数字为 <see cref="double"/>，数组为列表，对象为字典，与 SDK 按 JSON 取值的方式一致
    /// </remarks>
    private static Dictionary<string, object?>? ToArguments(JsonElement element)
        => element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            ? null
            : element.EnumerateObject().ToDictionary(property => property.Name, property => ToValue(property.Value));

    /// <summary>
    /// 一个 JSON 值的 .NET 值
    /// </summary>
    private static object? ToValue(JsonElement value)
        => value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            // 两个分支先装箱：否则条件表达式把 long 提升成 double，整数就丢了类型
            JsonValueKind.Number => value.TryGetInt64(out var integer) ? (object)integer : value.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => null,
            JsonValueKind.Array => value.EnumerateArray().Select(ToValue).ToList(),
            _ => value.EnumerateObject().ToDictionary(static property => property.Name, static property => ToValue(property.Value)),
        };

    /// <summary>
    /// 向量文件的对象模型
    /// </summary>
    private sealed record TemplateVectors(KeyVectors Keys, FormatVector[] Format, DescribeVector[] Describe);

    /// <summary>
    /// 合法与非法的消息键
    /// </summary>
    private sealed record KeyVectors(string[] Valid, string[] Invalid);

    /// <summary>
    /// 一次格式化
    /// </summary>
    /// <remarks>
    /// <see cref="Strict"/> 为 <see langword="null"/> 表示严格格式化失败；<see cref="Locale"/> 为空时按不变文化
    /// </remarks>
    private sealed record FormatVector(string Name, string Template, JsonElement Arguments, string Lenient, string? Strict, string? Locale = null);

    /// <summary>
    /// 一次 Describe
    /// </summary>
    private sealed record DescribeVector(string Key, JsonElement Arguments, string Text);
}
