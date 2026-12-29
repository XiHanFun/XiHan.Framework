// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using Grpc.Core;
using ProtoStatus = XiHan.Framework.Plugins.Protocol.V1.Status;

namespace XiHan.Framework.Plugins.Conformance.Verification;

/// <summary>
/// 用例里的核对：不符就以 <see cref="PluginCheckException"/> 结束用例
/// </summary>
/// <remarks>
/// 不依赖 xUnit，测试项目之外也能用；消息一律英文
/// </remarks>
internal static class PluginCheck
{
    /// <summary>
    /// 条件必须成立
    /// </summary>
    /// <param name="condition">要核对的条件</param>
    /// <param name="message">不成立时的说明</param>
    public static void True([DoesNotReturnIf(false)] bool condition, string message)
    {
        if (!condition)
        {
            Fail(message);
        }
    }

    /// <summary>
    /// 以不符结束用例
    /// </summary>
    /// <param name="message">哪一步不符、期望什么、得到什么</param>
    [DoesNotReturn]
    public static void Fail(string message) => throw new PluginCheckException(message);

    /// <summary>
    /// 条件成立时用例不适用，跳过
    /// </summary>
    /// <param name="condition">不适用的条件</param>
    /// <param name="reason">不适用的原因</param>
    public static void SkipWhen([DoesNotReturnIf(true)] bool condition, string reason)
    {
        if (condition)
        {
            throw new PluginCheckSkippedException(reason);
        }
    }

    /// <summary>
    /// 核对一次调用以 gRPC 状态 <paramref name="want"/> 结束
    /// </summary>
    /// <param name="call">要核对的调用</param>
    /// <param name="want">期望的 gRPC 状态码</param>
    /// <param name="what">正在核对的步骤，写进说明</param>
    public static async Task RefusedAsync(Func<Task> call, StatusCode want, string what)
    {
        try
        {
            await call().ConfigureAwait(false);
        }
        catch (RpcException exception)
        {
            // 调用被拒：状态码相符就通过
            True(exception.StatusCode == want, $"{what} must be refused with {want}, got {exception.StatusCode}: {exception.Status.Detail}");
            return;
        }

        // 走到这里说明调用成功了，没有按约定拒绝
        Fail($"{what} must be refused with {want}, got gRPC status OK.");
    }

    /// <summary>
    /// 核对 Status 是带消息键的业务失败
    /// </summary>
    /// <remarks>
    /// 码与键相等、<c>text</c> 为空（由宿主按目录翻译，<c>invocation.md</c> §3）、<c>details</c> 按 JSON 值等于 <paramref name="details"/>
    /// </remarks>
    /// <param name="status">插件应答里的状态</param>
    /// <param name="code">期望的错误码</param>
    /// <param name="key">期望的消息键</param>
    /// <param name="details">期望的细节</param>
    /// <param name="what">正在核对的步骤，写进说明</param>
    public static void Failure(ProtoStatus? status, string code, string key, JsonObject details, string what)
    {
        True(status is { Ok: false, Error: not null }, $"{what} must fail with {code} and message key '{key}', got {Describe(status)}.");
        var failure = status!.Error!;
        True(failure.Code == code && failure.MessageKey == key, $"{what} must fail with {code} and message key '{key}', got {failure.Code} and '{failure.MessageKey}'.");
        True(failure.Text.Length == 0, $"{what}: an error with a message key must leave text empty, got '{failure.Text}'.");
        True(SameDetails(failure.Details, details), $"{what}: details must equal {details.ToJsonString()} as a JSON value, got '{failure.Details}'.");
    }

    /// <summary>
    /// 把一个 Status 描述成可读文本：错误码、消息键、文案与细节
    /// </summary>
    /// <param name="status">要描述的状态；插件没写时为 <see langword="null"/></param>
    /// <returns>写进说明的英文文本</returns>
    public static string Describe(ProtoStatus? status) => status switch
    {
        null => "no status",
        { Ok: true } => "ok",
        { Error: null } => "failure without error",
        { Error: { } error } => $"{error.Code} (key '{error.MessageKey}', text '{error.Text}', details '{error.Details}')",
    };

    /// <summary>
    /// 按 JSON 值比较 <c>details</c> 文本与期望的对象
    /// </summary>
    /// <remarks>
    /// 成员顺序与空白可以不同，重复成员与多余成员都不相等
    /// </remarks>
    /// <param name="text">插件给的 <c>details</c> 文本</param>
    /// <param name="expected">期望的对象</param>
    /// <returns>两边的 JSON 值相等为真</returns>
    private static bool SameDetails(string text, JsonObject expected)
    {
        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false });
            return JsonNode.DeepEquals(JsonNode.Parse(document.RootElement.GetRawText()), expected);
        }
        catch (JsonException)
        {
            // 不是合法 JSON 或有重复成员：判为不相等
            return false;
        }
    }
}
