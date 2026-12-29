// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Microsoft.AspNetCore.Http;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Validation;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions;

namespace XiHan.Framework.Hosting.AspNetCore;

/// <summary>
/// RFC 9457 Problem Details 的响应体
/// </summary>
/// <remarks>
/// <c>code</c>、<c>traceId</c>、<c>errors</c>、<c>details</c> 是扩展成员：<c>errors</c> 只在 VALIDATION 种类的错误上出现，键是字段键（<see cref="SchemaViolation.Field"/>），值是该字段的消息数组；<c>details</c> 是 <see cref="Error.Details"/> 里的标量（字符串、布尔、数值、<see cref="Guid"/>、时间），按白名单输出，集合与对象不写。成员都经初始化器给出，以后加字段只加属性（ADR-0142）
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed record ProblemResponse
{
    /// <summary>
    /// 问题类型 URI：<c>urn:xihan:error:&lt;错误码&gt;</c>
    /// </summary>
    public required string Type { get; init; }

    /// <summary>
    /// 错误码的 KIND 段
    /// </summary>
    public required string Title { get; init; }

    /// <summary>
    /// HTTP 状态码
    /// </summary>
    public required int Status { get; init; }

    /// <summary>
    /// 错误说明
    /// </summary>
    /// <remarks>
    /// 装配了本地化时是调用方区域的文案，否则是 <see cref="Error.Message"/>
    /// </remarks>
    public required string Detail { get; init; }

    /// <summary>
    /// 请求路径
    /// </summary>
    public required string Instance { get; init; }

    /// <summary>
    /// 错误码
    /// </summary>
    public required string Code { get; init; }

    /// <summary>
    /// 调用的 trace-id
    /// </summary>
    public required string TraceId { get; init; }

    /// <summary>
    /// 字段级错误
    /// </summary>
    /// <remarks>
    /// 没有时为 <see langword="null"/>
    /// </remarks>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? Errors { get; init; }

    /// <summary>
    /// 标量细节
    /// </summary>
    /// <remarks>
    /// 没有时为 <see langword="null"/>
    /// </remarks>
    public IReadOnlyDictionary<string, object?>? Details { get; init; }

    /// <summary>
    /// 细节里保留给字段级错误的键
    /// </summary>
    public const string ErrorsKey = "errors";

    /// <summary>
    /// 细节里给出重试等待秒数的键
    /// </summary>
    /// <remarks>
    /// 内核的限流与熔断都带它；写 <c>Retry-After</c> 头时读它
    /// </remarks>
    private const string RetryAfterKey = "retryAfter";

    /// <summary>
    /// 从错误构造响应体
    /// </summary>
    /// <remarks>
    /// <c>detail</c> 给出时作为本地化后的说明，否则用 <see cref="Error.Message"/>；<c>translate</c> 把一条违规翻译成字段消息（宿主按调用方区域取文案），不给时用违规的原因文本
    /// <c>detail</c> 取 <c>null</c>、<c>translate</c> 取 <c>null</c>
    /// </remarks>
    /// <param name="error">要回给调用方的错误</param>
    /// <param name="instance">出错的请求路径</param>
    /// <param name="traceId">调用的 trace-id；还没有调用上下文时为空字符串</param>
    /// <returns>响应体</returns>
    public static ProblemResponse FromError(Error error, string instance, string traceId)
        => FromError(error, instance, traceId, null, null);

    /// <summary>
    /// 从错误构造响应体
    /// </summary>
    /// <remarks>
    /// <c>detail</c> 给出时作为本地化后的说明，否则用 <see cref="Error.Message"/>；<c>translate</c> 把一条违规翻译成字段消息（宿主按调用方区域取文案），不给时用违规的原因文本
    /// <c>translate</c> 取 <c>null</c>
    /// </remarks>
    /// <param name="error">要回给调用方的错误</param>
    /// <param name="instance">出错的请求路径</param>
    /// <param name="traceId">调用的 trace-id；还没有调用上下文时为空字符串</param>
    /// <param name="detail">已翻译的说明；为 <see langword="null"/> 时用错误自带的消息</param>
    /// <returns>响应体</returns>
    public static ProblemResponse FromError(Error error, string instance, string traceId, string? detail)
        => FromError(error, instance, traceId, detail, null);

    /// <summary>
    /// 从错误构造响应体
    /// </summary>
    /// <remarks>
    /// <paramref name="detail"/> 给出时作为本地化后的说明，否则用 <see cref="Error.Message"/>；<paramref name="translate"/> 把一条违规翻译成字段消息（宿主按调用方区域取文案），不给时用违规的原因文本
    /// </remarks>
    /// <param name="error">要回给调用方的错误</param>
    /// <param name="instance">出错的请求路径</param>
    /// <param name="traceId">调用的 trace-id；还没有调用上下文时为空字符串</param>
    /// <param name="detail">已翻译的说明；为 <see langword="null"/> 时用错误自带的消息</param>
    /// <param name="translate">把一条违规变成给调用方看的文案；为 <see langword="null"/> 时用违规的原因文本</param>
    /// <returns>响应体</returns>
    public static ProblemResponse FromError(Error error, string instance, string traceId, string? detail, Func<SchemaViolation, string>? translate)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(traceId);
        return new ProblemResponse
        {
            Type = $"urn:xihan:error:{error.Code}",
            Title = error.Kind,
            Status = StatusCodeFor(error),
            Detail = detail ?? error.Message,
            Instance = instance,
            Code = error.Code,
            TraceId = traceId,
            Errors = FieldErrorsOf(error, translate ?? (static violation => violation.Reason)),
            Details = ScalarDetailsOf(error),
        };
    }

    /// <summary>
    /// 错误码 KIND 段到 HTTP 状态码的映射
    /// </summary>
    /// <remarks>
    /// 两处按错误码细分：DENIED 里的认证失败（<see cref="IsAuthenticationFailure"/>）与需要二次验证（<see cref="IsStepUpRequired"/>）是 401，UNAVAILABLE 里的限流 <see cref="KernelErrors.RateLimited"/> 是 429
    /// </remarks>
    /// <param name="error">错误</param>
    /// <returns>HTTP 状态码</returns>
    public static int StatusCodeFor(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Kind switch
        {
            "VALIDATION" => StatusCodes.Status400BadRequest,
            "NOTFOUND" => StatusCodes.Status404NotFound,
            "CONFLICT" => StatusCodes.Status409Conflict,
            // 认证失败给 401：SECURITY_DENIED_001 未认证、SECURITY_DENIED_003 凭据无效 / 过期 / 签名不符（RFC 6750 §3.1 的 invalid_token）；
            // 需要二次验证同为 401（RFC 9470 的 insufficient_user_authentication），客户端据质询让用户重新验证；
            // 其余 DENIED 都是已认证但无权限，给 403。客户端与网关按 401 触发刷新、按 403 判定越权
            "DENIED" => IsAuthenticationFailure(error) || IsStepUpRequired(error) ? StatusCodes.Status401Unauthorized : StatusCodes.Status403Forbidden,
            // 限流是调用方在一段时间里用超了额度，给 429（RFC 6585 §4）；并发上限、熔断与存储不可达是服务端暂时接不住，给 503。
            // 网关按 503 摘实例、监控按 503 记故障，限流混在里面会把调用方自己的问题当成服务故障（ADR-0360）
            "UNAVAILABLE" => string.Equals(error.Code, KernelErrors.RateLimited, StringComparison.Ordinal) ? StatusCodes.Status429TooManyRequests : StatusCodes.Status503ServiceUnavailable,
            "TIMEOUT" => StatusCodes.Status504GatewayTimeout,
            "CANCELLED" => StatusCodes.Status408RequestTimeout,
            // 未知 KIND（含 UNEXPECTED 与内核 HOSTING 等）一律视为服务端错误
            _ => StatusCodes.Status500InternalServerError,
        };
    }

    /// <summary>
    /// 是否认证失败（HTTP 401）
    /// </summary>
    /// <remarks>
    /// <see cref="SecurityErrors.NotAuthenticated"/>（未认证）或 <see cref="SecurityErrors.InvalidCredential"/>（凭据无效、过期或签名不符）
    /// </remarks>
    /// <param name="error">错误</param>
    /// <returns>没有认证或凭据无效时为真</returns>
    public static bool IsAuthenticationFailure(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return string.Equals(error.Code, SecurityErrors.NotAuthenticated, StringComparison.Ordinal)
            || string.Equals(error.Code, SecurityErrors.InvalidCredential, StringComparison.Ordinal);
    }

    /// <summary>
    /// 是否需要二次验证（HTTP 401）
    /// </summary>
    /// <remarks>
    /// <see cref="SecurityErrors.StepUpRequired"/>：已认证，但最近一次认证超过了操作声明的有效期（RFC 9470，ADR-0365）
    /// </remarks>
    /// <param name="error">错误</param>
    /// <returns>要求重新验证身份时为真</returns>
    [ApiLevel(Stability.Preview, "5.0")]
    public static bool IsStepUpRequired(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return string.Equals(error.Code, SecurityErrors.StepUpRequired, StringComparison.Ordinal);
    }

    /// <summary>
    /// VALIDATION 错误的字段级错误
    /// </summary>
    /// <remarks>
    /// 细节 <c>errors</c> 里的违规按字段键分组（保持出现顺序），每条经 <paramref name="translate"/> 成文案；其他种类或没有违规为 <see langword="null"/>
    /// </remarks>
    /// <param name="error">错误</param>
    /// <param name="translate">把一条违规变成给调用方看的文案</param>
    /// <returns>字段键到文案的映射；不是校验错误或没有违规时为 <see langword="null"/></returns>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>>? FieldErrorsOf(Error error, Func<SchemaViolation, string> translate)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(translate);
        // 只有校验错误带违规列表，其余错误没有字段级信息
        if (!string.Equals(error.Kind, "VALIDATION", StringComparison.Ordinal)
            || error.Details is null
            || !error.Details.TryGetValue(ErrorsKey, out var raw)
            || raw is not IReadOnlyList<SchemaViolation> { Count: > 0 } violations)
        {
            return null;
        }

        var errors = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var order = new List<string>();
        // 同一字段的多条违规归到一起
        foreach (var violation in violations)
        {
            // 第一次见到这个字段：建列表并记下它的先后
            if (!errors.TryGetValue(violation.Field, out var messages))
            {
                messages = new List<string>();
                errors[violation.Field] = messages;
                order.Add(violation.Field);
            }

            ((List<string>)messages).Add(translate(violation));
        }

        // Dictionary 不保证顺序：按首次出现的字段序重建，让响应里的字段顺序与载荷一致
        return order.ToDictionary(static field => field, field => errors[field], StringComparer.Ordinal);
    }

    /// <summary>
    /// 细节里的标量
    /// </summary>
    /// <remarks>
    /// 字符串、布尔、整数与浮点、<see cref="decimal"/>、<see cref="Guid"/>、<see cref="DateTimeOffset"/> / <see cref="DateTime"/> / <see cref="TimeSpan"/>、字符；其余（集合、对象、违规列表）不收，<see cref="ErrorsKey"/> 也不收。没有标量为 <see langword="null"/>
    /// </remarks>
    /// <param name="error">错误</param>
    /// <returns>标量细节；一个都没有时为 <see langword="null"/></returns>
    public static IReadOnlyDictionary<string, object?>? ScalarDetailsOf(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        // 错误没有带细节
        if (error.Details is null)
        {
            return null;
        }

        Dictionary<string, object?>? scalars = null;
        foreach (var (name, value) in error.Details)
        {
            // 违规列表单独写成 errors；集合与对象可能带着内部结构，不写给调用方
            if (string.Equals(name, ErrorsKey, StringComparison.Ordinal) || !IsScalar(value))
            {
                continue;
            }

            scalars ??= new Dictionary<string, object?>(StringComparer.Ordinal);
            scalars[name] = value;
        }

        return scalars;
    }

    /// <summary>
    /// 按 RFC 9457 写出响应体：七个标准 / 已有成员，再按有无写 <c>errors</c> 与 <c>details</c>
    /// </summary>
    /// <param name="writer">JSON 写入器</param>
    public void WriteTo(Utf8JsonWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStartObject();
        writer.WriteString("type", Type);
        writer.WriteString("title", Title);
        writer.WriteNumber("status", Status);
        writer.WriteString("detail", Detail);
        writer.WriteString("instance", Instance);
        writer.WriteString("code", Code);
        writer.WriteString("traceId", TraceId);
        // 有字段级错误才写 errors
        if (Errors is { Count: > 0 })
        {
            writer.WriteStartObject("errors");
            foreach (var (field, messages) in Errors)
            {
                writer.WriteStartArray(field);
                foreach (var message in messages)
                {
                    writer.WriteStringValue(message);
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        // 有标量细节才写 details
        if (Details is { Count: > 0 })
        {
            writer.WriteStartObject("details");
            foreach (var (name, value) in Details)
            {
                WriteScalar(writer, name, value);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }

    /// <summary>
    /// <c>Retry-After</c> 头的秒数
    /// </summary>
    /// <remarks>
    /// 状态码是 429 或 503、<see cref="Error.Details"/> 的 <c>retryAfter</c> 是非负数值时给出，带小数的向上取整；没有、为负、不是数值或超出 <see cref="int"/> 时为空，其余状态码也为空（ADR-0360）
    /// </remarks>
    /// <param name="error">错误</param>
    /// <param name="status">响应的状态码</param>
    /// <returns>非负的整秒数；不该写这个头时为 <see langword="null"/></returns>
    internal static int? RetryAfterSecondsOf(Error error, int status)
    {
        // 其他状态码不写这个头；错误没有给出等待时长时也不写
        if (status is not (StatusCodes.Status429TooManyRequests or StatusCodes.Status503ServiceUnavailable) || error.Details is not { } details || !details.TryGetValue(RetryAfterKey, out var value))
        {
            return null;
        }

        // 详情可能来自插件或线上还原，数值类型不定：整数原样，浮点与十进制向上取整，不让客户端提前重试
        var seconds = value switch
        {
            int number => number,
            long number => number,
            short number => number,
            byte number => number,
            sbyte number => number,
            uint number => number,
            ulong number => number,
            ushort number => number,
            double number => number,
            float number => number,
            decimal number => (double)number,
            _ => double.NaN,
        };
        if (!double.IsFinite(seconds) || seconds < 0)
        {
            return null;
        }

        var whole = Math.Ceiling(seconds);
        return whole <= int.MaxValue ? (int)whole : null;
    }

    /// <summary>
    /// 值是否属于白名单标量
    /// </summary>
    /// <param name="value">细节的值</param>
    /// <returns>可以直接写进 JSON 时为真</returns>
    private static bool IsScalar(object? value)
        => value is null or string or bool or int or long or short or byte or sbyte or uint or ulong or ushort or double or float or decimal or Guid or DateTimeOffset or DateTime or TimeSpan or char;

    /// <summary>
    /// 写一个标量成员
    /// </summary>
    /// <remarks>
    /// 数值按数值、布尔按布尔、其余按字符串（时间为 ISO 8601，时长为不变区域文本）。非数与无穷不是合法的 JSON 数字，写成字符串 <c>NaN</c>、<c>Infinity</c>、<c>-Infinity</c>
    /// </remarks>
    /// <param name="writer">JSON 写入器</param>
    /// <param name="name">成员名</param>
    /// <param name="value">已确认是标量的值</param>
    private static void WriteScalar(Utf8JsonWriter writer, string name, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNull(name);
                break;
            case string text:
                writer.WriteString(name, text);
                break;
            case bool flag:
                writer.WriteBoolean(name, flag);
                break;
            case int number:
                writer.WriteNumber(name, number);
                break;
            case long number:
                writer.WriteNumber(name, number);
                break;
            case short number:
                writer.WriteNumber(name, number);
                break;
            case byte number:
                writer.WriteNumber(name, number);
                break;
            case sbyte number:
                writer.WriteNumber(name, number);
                break;
            case uint number:
                writer.WriteNumber(name, number);
                break;
            case ulong number:
                writer.WriteNumber(name, number);
                break;
            case ushort number:
                writer.WriteNumber(name, number);
                break;
            case double number when double.IsFinite(number):
                writer.WriteNumber(name, number);
                break;
            case float number when float.IsFinite(number):
                writer.WriteNumber(name, number);
                break;
            case double or float:
                // 上面没接住的是非数与无穷
                writer.WriteString(name, Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture));
                break;
            case decimal number:
                writer.WriteNumber(name, number);
                break;
            case Guid guid:
                writer.WriteString(name, guid);
                break;
            case DateTimeOffset time:
                writer.WriteString(name, time);
                break;
            case DateTime time:
                writer.WriteString(name, time);
                break;
            case TimeSpan duration:
                writer.WriteString(name, duration.ToString("c", System.Globalization.CultureInfo.InvariantCulture));
                break;
            case char character:
                writer.WriteString(name, character.ToString());
                break;
            default:
                // IsScalar 已过滤，这里只是让 switch 完整
                break;
        }
    }
}
