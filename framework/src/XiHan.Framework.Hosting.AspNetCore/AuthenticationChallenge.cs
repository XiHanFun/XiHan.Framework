// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions;
using XiHan.Framework.Security.Abstractions.Authentication;

namespace XiHan.Framework.Hosting.AspNetCore;

/// <summary>
/// 401 响应的 <c>WWW-Authenticate</c> 质询（RFC 7235 §3.1 要求 401 至少带一个）
/// </summary>
/// <remarks>
/// 凭据无效（<see cref="SecurityErrors.InvalidCredential"/>）时只质询被拒的那个方案：Bearer 带 <c>error="invalid_token"</c>（RFC 6750 §3.1，过期、签名不符、格式错都归此类，不细分原因），其他方案只写方案名；未认证（<see cref="SecurityErrors.NotAuthenticated"/>，请求没有凭据）时按已装配认证处理器的方案逐个质询，不带错误码（RFC 6750 §3）。
/// 需要二次验证（<see cref="SecurityErrors.StepUpRequired"/>）时只质询出示的方案：Bearer 带 RFC 9470 §3 的 <c>error="insufficient_user_authentication"</c> 与 <c>max_age</c>（取错误详情的 <c>maxAge</c>），其他方案只写方案名（ADR-0365）
/// </remarks>
internal static class AuthenticationChallenge
{
    /// <summary>
    /// Bearer 方案名
    /// </summary>
    private const string BearerScheme = "Bearer";

    /// <summary>
    /// 计算质询
    /// </summary>
    /// <remarks>
    /// 不是认证失败或需要二次验证、或没有可质询的方案时为空
    /// </remarks>
    /// <param name="error">响应的错误</param>
    /// <param name="presented">请求出示的凭据；没有为无值</param>
    /// <param name="schemes">已装配认证处理器的方案名，按登记顺序</param>
    /// <returns>每个 <c>WWW-Authenticate</c> 头的值；没有可给的质询时为空集合</returns>
    public static IReadOnlyList<string> For(Error error, Maybe<AuthenticationCredential> presented, IEnumerable<string> schemes)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(schemes);
        var stepUp = ProblemResponse.IsStepUpRequired(error);
        // 不是要让客户端重新认证的错误，不带质询
        if (!stepUp && !ProblemResponse.IsAuthenticationFailure(error))
        {
            return [];
        }

        // 方案名不区分大小写：按处理器登记的写法输出（出示的凭据可能写成 bearer）
        var registered = schemes.Where(static s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // 凭据无效或要二次验证：只质询出示过的那个方案，告诉客户端问题出在哪
        if ((stepUp || string.Equals(error.Code, SecurityErrors.InvalidCredential, StringComparison.Ordinal)) && presented.TryGetValue(out var credential))
        {
            var scheme = registered.FirstOrDefault(s => string.Equals(s, credential.Scheme, StringComparison.OrdinalIgnoreCase)) ?? credential.Scheme;
            // 错误参数是 Bearer 方案的约定，其他方案只给方案名
            if (!string.Equals(scheme, BearerScheme, StringComparison.OrdinalIgnoreCase))
            {
                return [scheme];
            }

            return [stepUp ? scheme + " error=\"insufficient_user_authentication\"" + MaxAgeParameter(error) : $"{scheme} error=\"invalid_token\""];
        }

        // 没有出示凭据：把能用的方案都列出来
        return registered;
    }

    /// <summary>
    /// 质询的 <c>max_age</c> 参数
    /// </summary>
    /// <remarks>
    /// 错误详情的 <c>maxAge</c> 是整数时写成带引号的十进制（与 RFC 9470 §3 的示例同形），没有或不是整数时不写
    /// </remarks>
    /// <param name="error">需要二次验证的错误</param>
    /// <returns>以逗号开头的参数文本；没有可用的值时为空字符串</returns>
    private static string MaxAgeParameter(Error error)
    {
        // 错误没有带有效期，质询里不写
        if (error.Details is not { } details || !details.TryGetValue("maxAge", out var value))
        {
            return string.Empty;
        }

        // 详情经插件协议或线上还原时整数可能是 long 或 double，按值取整数，不是整数就不写
        long? seconds = value switch
        {
            int i => i,
            long l => l,
            double d when double.IsFinite(d) && d == Math.Floor(d) && Math.Abs(d) < long.MaxValue => (long)d,
            _ => null,
        };
        return seconds is { } s ? ", max_age=\"" + s.ToString(CultureInfo.InvariantCulture) + "\"" : string.Empty;
    }
}
