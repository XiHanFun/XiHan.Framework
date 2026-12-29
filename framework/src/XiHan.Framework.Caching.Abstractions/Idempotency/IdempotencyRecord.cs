// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Abstractions.Idempotency;

/// <summary>
/// 幂等记录
/// </summary>
/// <remarks>
/// 处理中标记或已完成的调用结果。失败结果保留错误码、已解析文案、消息键与字符串化的参数，回放时还原为可本地化的 <see cref="Error"/>。操作调用还记下操作 ID，成功时连同响应（XGI 的 JSON 编码）一起记，回放时还原响应（RFC-0006）；响应编成的是空载荷（插件代理交回的应答没有响应体）时不记 <see cref="Response"/>，记 <see cref="EmptyResponse"/>（ADR-0318）。这是幂等中间件自己的存储格式，不对外公开（ADR-0142）
/// </remarks>
/// <param name="State">记录状态：<see cref="InProgressState"/> 或 <see cref="CompletedState"/></param>
/// <param name="ErrorCode">失败时的错误码；成功为 <see langword="null"/></param>
/// <param name="ErrorMessage">失败时已解析的文案；键错误未解析时为 <see langword="null"/></param>
/// <param name="ErrorMessageKey">失败时的消息键；自由文本错误为 <see langword="null"/></param>
/// <param name="ErrorDetails">失败时的模板参数，值已按不变文化转成字符串</param>
/// <param name="Operation">首次调用的操作 ID；不是操作调用为 <see langword="null"/></param>
/// <param name="Response">操作调用成功时的响应 JSON；失败、不是操作调用或响应没有响应体时为 <see langword="null"/></param>
/// <param name="EmptyResponse">操作调用成功、响应编成的是空载荷（没有响应体）时为真；为假时不写进记录，以前写下的记录照旧读得出</param>
internal sealed record IdempotencyRecord(
    string State,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    string? ErrorMessageKey = null,
    IReadOnlyDictionary<string, string>? ErrorDetails = null,
    string? Operation = null,
    JsonElement? Response = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool EmptyResponse = false)
{
    /// <summary>
    /// 处理中状态
    /// </summary>
    public const string InProgressState = "in-progress";

    /// <summary>
    /// 已完成状态
    /// </summary>
    public const string CompletedState = "completed";

    /// <summary>
    /// 处理中标记
    /// </summary>
    public static IdempotencyRecord InProgress { get; } = new(InProgressState);

    /// <summary>
    /// 是否处理中
    /// </summary>
    public bool IsInProgress => string.Equals(State, InProgressState, StringComparison.Ordinal);

    /// <summary>
    /// 由调用结果生成已完成记录
    /// </summary>
    /// <param name="outcome">首次调用的结果</param>
    /// <returns>状态为已完成的记录；失败时带着错误码、文案、消息键与参数</returns>
    public static IdempotencyRecord From(Result outcome)
    {
        // 成功不带错误信息；响应体由中间件另行补上
        if (outcome.IsSuccess)
        {
            return new(CompletedState);
        }

        var error = outcome.Error!;
        return new(CompletedState, error.Code, error.Text, error.MessageKey, Stringify(error.Details));
    }

    /// <summary>
    /// 还原为调用结果
    /// </summary>
    /// <remarks>
    /// 失败记录还原为带消息键与参数的 <see cref="Error"/>
    /// </remarks>
    /// <returns>成功，或与首次调用等价的失败</returns>
    public Result ToResult()
    {
        // 没有错误码的记录就是成功
        if (ErrorCode is null)
        {
            return Result.Success();
        }

        var details = ErrorDetails is null ? null : ErrorDetails.ToDictionary(static d => d.Key, static d => (object?)d.Value, StringComparer.Ordinal);
        if (ErrorMessageKey is not null)
        {
            // 键错误：按键还原，回放时仍可按调用方区域翻译；已解析的文案一并带回
            var error = new Error(ErrorCode, ErrorMessageKey, details);
            return Result.Failure(string.IsNullOrWhiteSpace(ErrorMessage) ? error : error.WithText(ErrorMessage));
        }

        // 自由文本错误：没有文案的旧记录用错误码占位，保证文本非空契约
        return Result.Failure(Error.Literal(ErrorCode, string.IsNullOrWhiteSpace(ErrorMessage) ? ErrorCode : ErrorMessage, details));
    }

    /// <summary>
    /// 把参数值按不变文化转成字符串，便于源生成序列化且回放时格式化结果与原始一致
    /// </summary>
    /// <param name="details">错误的参数；没有时为 <see langword="null"/></param>
    /// <returns>参数名到文本；没有参数时为 <see langword="null"/></returns>
    private static Dictionary<string, string>? Stringify(IReadOnlyDictionary<string, object?>? details)
        => details?.ToDictionary(static d => d.Key, static d => Convert.ToString(d.Value, CultureInfo.InvariantCulture) ?? string.Empty, StringComparer.Ordinal);
}
