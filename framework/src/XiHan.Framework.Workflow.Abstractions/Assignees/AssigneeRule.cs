// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Values;

namespace XiHan.Framework.Workflow.Abstractions.Assignees;

/// <summary>
/// 指派规则：类型（<see cref="AssigneeRuleTypes"/> 或应用登记的类型）与参数
/// </summary>
/// <param name="Type">规则类型</param>
/// <param name="Values">参数</param>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record AssigneeRule(string Type, IReadOnlyList<string> Values)
{
    /// <summary>
    /// 规则类型
    /// </summary>
    public string Type { get; } = !string.IsNullOrWhiteSpace(Type) ? Type : throw new ArgumentException("The rule type must not be empty.", nameof(Type));

    /// <summary>
    /// 参数
    /// </summary>
    public IReadOnlyList<string> Values { get; } = Values ?? throw new ArgumentNullException(nameof(Values));

    /// <summary>
    /// 从 JSON 数组解析
    /// </summary>
    /// <remarks>
    /// 每项 <c>{ "type": "...", "values": [...] }</c>（<c>values</c> 可是逗号分隔字符串）；<see langword="null"/> 为空列表
    /// </remarks>
    /// <param name="node">规则数组的 JSON 值；为 <see langword="null"/> 表示没配</param>
    /// <returns>解析出的规则；不是数组或某项没有类型时为错误</returns>
    public static Result<IReadOnlyList<AssigneeRule>> Parse(JsonNode? node)
    {
        // 没配规则：空列表，不是错误
        if (node is null)
        {
            return Result.Success<IReadOnlyList<AssigneeRule>>([]);
        }

        // 给了但不是数组
        if (node is not JsonArray array)
        {
            return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.AssigneeRulesNotArray);
        }

        var rules = new List<AssigneeRule>(array.Count);
        // 逐项解析，有一项不合法就整体失败
        foreach (var item in array)
        {
            // 每项必须是带 type 的对象
            if (item is not JsonObject obj || !obj.TryGetPropertyValue("type", out var type) || type is not JsonValue typeValue)
            {
                return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.AssigneeRuleTypeMissing);
            }

            var typeName = WorkflowValues.AsString(typeValue);
            // 类型名不能为空白
            if (string.IsNullOrWhiteSpace(typeName))
            {
                return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.AssigneeRuleTypeMissing);
            }

            // 没有 values 时参数为空列表，够不够由 Provider 校验
            rules.Add(new AssigneeRule(typeName, WorkflowValues.ToStringList(obj.TryGetPropertyValue("values", out var values) ? values : null)));
        }

        return rules;
    }

    /// <summary>
    /// 转成 JSON（设计器与 Builder 用）
    /// </summary>
    /// <returns>新建的对象，形状与 <c>Parse</c> 读取的一致</returns>
    public JsonObject ToJson() => new()
    {
        ["type"] = Type,
        ["values"] = new JsonArray(Values.Select(static value => (JsonNode?)JsonValue.Create(value)).ToArray()),
    };
}
