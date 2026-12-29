// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Definitions;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Abstractions.Serialization;
using XiHan.Framework.Workflow.Abstractions.Values;

namespace XiHan.Framework.Workflow.Abstractions.Activities;

/// <summary>
/// 内置活动的失败原因：每种一个消息键
/// </summary>
/// <remarks>
/// 面向人的文案按调用方的区域本地化（RFC-0010，ADR-0105），参数里只放属性名与属性的原值，不放英文句子
/// </remarks>
internal static class ActivityFailures
{
    /// <summary>
    /// 节点超时
    /// </summary>
    /// <param name="node">流程节点</param>
    /// <returns>节点故障的错误（<c>WORKFLOW_UNEXPECTED_001</c>），参数里带节点 ID</returns>
    public static Error TimedOut(WorkflowNode node)
        => Error.Unexpected(WorkflowErrors.ActivityFailed, WorkflowMessages.NodeTimedOut, details: MessageArguments.Of(("node", node.Id)));

    /// <summary>
    /// 子流程没有正常完成
    /// </summary>
    /// <remarks>
    /// 子实例的故障（回调输入里 <see cref="WorkflowReservedNames.ChildFaultInput"/>，<see cref="WorkflowFault"/> 的 JSON）是内层原因，子实例的文案随外层一起按调用方的区域本地化。故障、取消、终止各一个消息键，状态名不进文案（ADR-0106）；参数 <c>status</c> 仍是枚举名
    /// </remarks>
    /// <param name="inputs">子流程回调输入：子实例的 ID、状态、变量与故障</param>
    /// <param name="status">子实例状态的枚举名；手工恢复书签时可能是别的值</param>
    /// <returns>节点故障的错误（<c>WORKFLOW_UNEXPECTED_001</c>），子实例有故障时作为内层原因</returns>
    public static Error ChildFailed(JsonObject inputs, string status)
    {
        // 子实例 ID 写进文案，没给时为空串；子实例没有故障时没有内层原因
        var id = inputs[WorkflowReservedNames.ChildInstanceIdInput] is JsonValue child ? WorkflowValues.AsString(child) : string.Empty;
        var inner = WorkflowJson.DeserializeFault(inputs[WorkflowReservedNames.ChildFaultInput])?.ToError();
        var details = MessageArguments.Of(("id", id), ("status", status));

        // 引擎回调给的是终态的枚举名；手工恢复书签给的别的值没有对应的说法，报通用的键、状态原样
        if (string.Equals(status, nameof(WorkflowInstanceStatus.Faulted), StringComparison.OrdinalIgnoreCase))
        {
            return Error.Unexpected(WorkflowErrors.ActivityFailed, WorkflowMessages.ChildFaulted, details, inner);
        }

        // 取消与故障分开报，文案才说得清子实例是怎么结束的
        if (string.Equals(status, nameof(WorkflowInstanceStatus.Canceled), StringComparison.OrdinalIgnoreCase))
        {
            return Error.Unexpected(WorkflowErrors.ActivityFailed, WorkflowMessages.ChildCanceled, details, inner);
        }

        // 子实例被终止报终止的键，其余取值报通用的键
        return string.Equals(status, nameof(WorkflowInstanceStatus.Terminated), StringComparison.OrdinalIgnoreCase)
            ? Error.Unexpected(WorkflowErrors.ActivityFailed, WorkflowMessages.ChildTerminated, details, inner)
            : Error.Unexpected(WorkflowErrors.ActivityFailed, WorkflowMessages.ChildFailed, details, inner);
    }

    /// <summary>
    /// 属性必须是正的秒数
    /// </summary>
    /// <param name="name">不合法的节点属性名</param>
    /// <returns>校验错误（<c>WORKFLOW_VALIDATION_002</c>）</returns>
    public static Error NotSeconds(string name)
        => Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.PropertyNotSeconds, MessageArguments.Of(("name", name)));

    /// <summary>
    /// 属性的秒数超过上限
    /// </summary>
    /// <param name="name">不合法的节点属性名</param>
    /// <param name="max">允许的最长时长，文案里按秒显示</param>
    /// <returns>校验错误（<c>WORKFLOW_VALIDATION_002</c>）</returns>
    public static Error SecondsOverLimit(string name, TimeSpan max)
        => Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.PropertySecondsOverLimit, MessageArguments.Of(("name", name), ("max", max.TotalSeconds)));

    /// <summary>
    /// 属性的项数超过上限
    /// </summary>
    /// <param name="name">不合法的节点属性名</param>
    /// <param name="count">实际的项数</param>
    /// <param name="max">允许的最大项数</param>
    /// <returns>校验错误（<c>WORKFLOW_VALIDATION_002</c>）</returns>
    public static Error TooManyItems(string name, int count, int max)
        => Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.PropertyTooManyItems, MessageArguments.Of(("name", name), ("count", count), ("max", max)));

    /// <summary>
    /// 属性必须是日期时间
    /// </summary>
    /// <param name="name">不合法的节点属性名</param>
    /// <returns>校验错误（<c>WORKFLOW_VALIDATION_002</c>）</returns>
    public static Error NotDateTime(string name)
        => Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.PropertyNotDateTime, MessageArguments.Of(("name", name)));

    /// <summary>
    /// 属性不能为空
    /// </summary>
    /// <param name="name">不合法的节点属性名</param>
    /// <returns>校验错误（<c>WORKFLOW_VALIDATION_002</c>）</returns>
    public static Error Empty(string name)
        => Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.PropertyEmpty, MessageArguments.Of(("name", name)));

    /// <summary>
    /// 属性的值不是 cron 表达式
    /// </summary>
    /// <param name="name">不合法的节点属性名</param>
    /// <param name="value">属性的当前值，写进文案</param>
    /// <returns>校验错误（<c>WORKFLOW_VALIDATION_002</c>）</returns>
    public static Error NotCron(string name, string value)
        => Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.PropertyNotCron, MessageArguments.Of(("name", name), ("value", value)));

    /// <summary>
    /// 属性的值不是时区
    /// </summary>
    /// <param name="name">不合法的节点属性名</param>
    /// <param name="value">属性的当前值，写进文案</param>
    /// <returns>校验错误（<c>WORKFLOW_VALIDATION_002</c>）</returns>
    public static Error NotTimeZone(string name, string value)
        => Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.PropertyNotTimeZone, MessageArguments.Of(("name", name), ("value", value)));

    /// <summary>
    /// cron 表达式五年内没有下一次触发
    /// </summary>
    /// <param name="name">不合法的节点属性名</param>
    /// <param name="value">属性的当前值，写进文案</param>
    /// <returns>校验错误（<c>WORKFLOW_VALIDATION_002</c>）</returns>
    public static Error CronExhausted(string name, string value)
        => Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.PropertyCronExhausted, MessageArguments.Of(("name", name), ("value", value)));

    /// <summary>
    /// 属性至少需要一个信号名
    /// </summary>
    /// <param name="name">不合法的节点属性名</param>
    /// <returns>校验错误（<c>WORKFLOW_VALIDATION_002</c>）</returns>
    public static Error NoSignal(string name)
        => Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.PropertyNoSignal, MessageArguments.Of(("name", name)));

    /// <summary>
    /// 实例没有关联 ID，又没有允许任意关联
    /// </summary>
    /// <param name="name">控制「接受任意关联」的节点属性名，提示可以打开它</param>
    /// <returns>校验错误（<c>WORKFLOW_VALIDATION_002</c>）</returns>
    public static Error NeedsCorrelation(string name)
        => Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.PropertyNeedsCorrelation, MessageArguments.Of(("name", name)));

    /// <summary>
    /// 属性的求值结果必须是数组
    /// </summary>
    /// <param name="name">不合法的节点属性名</param>
    /// <returns>校验错误（<c>WORKFLOW_VALIDATION_002</c>）</returns>
    public static Error NotArray(string name)
        => Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.PropertyNotArray, MessageArguments.Of(("name", name)));

    /// <summary>
    /// 属性的值不是绝对 HTTP URL
    /// </summary>
    /// <param name="name">不合法的节点属性名</param>
    /// <param name="value">属性的当前值，写进文案</param>
    /// <returns>校验错误（<c>WORKFLOW_VALIDATION_002</c>）</returns>
    public static Error NotUrl(string name, string value)
        => Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.PropertyNotUrl, MessageArguments.Of(("name", name), ("value", value)));

    /// <summary>
    /// 属性的值不是支持的 HTTP 方法
    /// </summary>
    /// <param name="name">不合法的节点属性名</param>
    /// <param name="value">属性的当前值，写进文案</param>
    /// <returns>校验错误（<c>WORKFLOW_VALIDATION_002</c>）</returns>
    public static Error NotHttpMethod(string name, string value)
        => Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.PropertyNotHttpMethod, MessageArguments.Of(("name", name), ("value", value)));

    /// <summary>
    /// 属性里的请求头不合法
    /// </summary>
    /// <param name="name">不合法的节点属性名</param>
    /// <param name="header">不合法的请求头名，写进文案</param>
    /// <returns>校验错误（<c>WORKFLOW_VALIDATION_002</c>）</returns>
    public static Error HeaderInvalid(string name, string header)
        => Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.PropertyHeaderInvalid, MessageArguments.Of(("name", name), ("value", header)));

    /// <summary>
    /// 属性的值不是媒体类型
    /// </summary>
    /// <param name="name">不合法的节点属性名</param>
    /// <param name="value">属性的当前值，写进文案</param>
    /// <returns>校验错误（<c>WORKFLOW_VALIDATION_002</c>）</returns>
    public static Error NotMediaType(string name, string value)
        => Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.PropertyNotMediaType, MessageArguments.Of(("name", name), ("value", value)));

    /// <summary>
    /// 属性里的项不是表达式
    /// </summary>
    /// <param name="name">不合法的节点属性名</param>
    /// <param name="entry">属性对象里不是表达式的那一项的键，写进文案</param>
    /// <returns>校验错误（<c>WORKFLOW_VALIDATION_002</c>）</returns>
    public static Error NotExpression(string name, string entry)
        => Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.PropertyNotExpression, MessageArguments.Of(("name", name), ("value", entry)));

    /// <summary>
    /// 属性的值不是工作流名称
    /// </summary>
    /// <param name="name">不合法的节点属性名</param>
    /// <param name="value">属性的当前值，写进文案</param>
    /// <returns>校验错误（<c>WORKFLOW_VALIDATION_002</c>）</returns>
    public static Error NotWorkflowName(string name, string value)
        => Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.PropertyNotWorkflowName, MessageArguments.Of(("name", name), ("value", value)));

    /// <summary>
    /// 属性的值不在允许的取值里
    /// </summary>
    /// <param name="name">不合法的节点属性名</param>
    /// <param name="value">属性的当前值，写进文案</param>
    /// <returns>校验错误（<c>WORKFLOW_VALIDATION_002</c>）</returns>
    public static Error UnknownValue(string name, string value)
        => Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.PropertyUnknownValue, MessageArguments.Of(("name", name), ("value", value)));

    /// <summary>
    /// 属性的值不在允许的取值里（按属性的 JSON 原值）
    /// </summary>
    /// <param name="name">不合法的节点属性名</param>
    /// <param name="value">属性的 JSON 原值：标量取文本，对象与数组取 JSON 文本，<see langword="null"/> 为空串</param>
    /// <returns>校验错误（<c>WORKFLOW_VALIDATION_002</c>）</returns>
    public static Error UnknownValue(string name, JsonNode? value)
        => UnknownValue(name, value is JsonValue scalar ? WorkflowValues.AsString(scalar) : value?.ToJsonString() ?? string.Empty);

    /// <summary>
    /// 属性必须是正整数或百分比
    /// </summary>
    /// <param name="name">不合法的节点属性名</param>
    /// <returns>校验错误（<c>WORKFLOW_VALIDATION_002</c>）</returns>
    public static Error NotThreshold(string name)
        => Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.PropertyNotThreshold, MessageArguments.Of(("name", name)));

    /// <summary>
    /// 属性必须是整数
    /// </summary>
    /// <param name="name">不合法的节点属性名</param>
    /// <returns>校验错误（<c>WORKFLOW_VALIDATION_002</c>）</returns>
    public static Error NotInteger(string name)
        => Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.PropertyNotInteger, MessageArguments.Of(("name", name)));
}
