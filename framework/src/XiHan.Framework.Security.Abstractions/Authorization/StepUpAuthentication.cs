// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text.RegularExpressions;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Security.Abstractions.Authorization;

/// <summary>
/// 二次验证的判定
/// </summary>
/// <remarks>
/// 操作契约声明了 <see cref="Kernel.Operations.OperationContract.StepUpMaxAge"/> 时，Authorize 阶段在权限码或策略满足之后按它判定（RFC-0008「二次验证」，ADR-0365）。声明名固定为 OpenID Connect 的 <c>auth_time</c> 与 RFC 8693 的 <c>act</c>，不随 <see cref="SecurityOptions"/> 的声明名配置变化。怎么验证、验证之后怎么换发带新 <c>auth_time</c> 的令牌由应用负责
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static partial class StepUpAuthentication
{
    /// <summary>
    /// 最近一次认证时刻的声明名
    /// </summary>
    /// <remarks>
    /// OpenID Connect Core §2：自 1970-01-01T00:00:00Z 起的秒数，可带小数
    /// </remarks>
    public const string AuthTimeClaim = "auth_time";

    /// <summary>
    /// 代为操作者的声明名
    /// </summary>
    /// <remarks>
    /// RFC 8693 §4.1：主体带它即以别人的身份代为操作（模仿登录等），不论值是什么
    /// </remarks>
    public const string ActorClaim = "act";

    /// <summary>
    /// 判定主体是否满足二次验证
    /// </summary>
    /// <remarks>
    /// 按顺序：未认证为 <see cref="SecurityErrors.NotAuthenticated"/>；带 <see cref="ActorClaim"/> 为 <see cref="SecurityErrors.StepUpDelegated"/>；<see cref="AuthTimeClaim"/> 没有、不止一个值、不是 JSON 数字的写法或不是有限数，或距 <paramref name="now"/> 超过 <paramref name="maxAge"/> 秒为 <see cref="SecurityErrors.StepUpRequired"/>（详情 <c>maxAge</c>）；等于有效期与晚于现在都算满足
    /// </remarks>
    /// <param name="principal">调用的主体</param>
    /// <param name="maxAge">有效期（秒），正数</param>
    /// <param name="now">现在</param>
    /// <returns>满足为成功；不满足时为对应的错误</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxAge"/> 不是正数</exception>
    public static Result Evaluate(Principal principal, int maxAge, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxAge);
        // 没登录：先去登录，谈不上二次验证
        if (!principal.IsAuthenticated)
        {
            return Result.Failure(Error.Denied(SecurityErrors.NotAuthenticated, SecurityMessages.AuthenticationRequired));
        }

        // 代为操作的身份先于有效期判定：模仿者即使刚验证过也不能替别人做敏感操作，客户端据 403 不弹验证框
        if (principal.ClaimValues(ActorClaim).Any())
        {
            return Result.Failure(Error.Denied(SecurityErrors.StepUpDelegated, SecurityMessages.StepUpDelegated));
        }

        // 比较按秒的实数、不取整：签发方写的小数秒照算，等于有效期仍满足；auth_time 晚于现在（签发方时钟快）差值为负，同样满足
        var required = Result.Failure(Error.Denied(SecurityErrors.StepUpRequired, SecurityMessages.StepUpRequired, MessageArguments.Of(("maxAge", maxAge))));
        // 读不出最近一次认证的时刻：按没验证过处理
        if (!TryReadAuthTime(principal, out var authTime))
        {
            return required;
        }

        var elapsed = now.ToUnixTimeMilliseconds() / 1000d - authTime;
        return elapsed > maxAge ? required : Result.Success();
    }

    /// <summary>
    /// 读主体的最近一次认证时刻（Unix 秒）
    /// </summary>
    /// <remarks>
    /// 恰好一个值、是 JSON 数字的写法且换算成有限数时成功；多个值不取其一，免得签发方之外的来源混进来的值被选中
    /// </remarks>
    /// <param name="principal">主体</param>
    /// <param name="seconds">自 1970-01-01T00:00:00Z 起的秒数</param>
    /// <returns>读出来为真；没有、不止一个或写法不对为假</returns>
    public static bool TryReadAuthTime(Principal principal, out double seconds)
    {
        ArgumentNullException.ThrowIfNull(principal);
        seconds = 0;
        using var values = principal.ClaimValues(AuthTimeClaim).GetEnumerator();
        // 没有这个声明
        if (!values.MoveNext())
        {
            return false;
        }

        var text = values.Current;
        // 不止一个值，或不是 JSON 数字的写法
        if (values.MoveNext() || !JsonNumber().IsMatch(text))
        {
            return false;
        }

        // 文法已排除 NaN、Infinity 与空白；1e400 这类超出范围的写法解析成无穷，同样不收
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) && double.IsFinite(seconds);
    }

    /// <summary>
    /// JSON 数字的文法
    /// </summary>
    /// <remarks>
    /// RFC 8259 §6：可带负号、不带 + 号与前导零，小数点两侧都要有数字，指数可带符号
    /// </remarks>
    /// <returns>编译期生成的正则</returns>
    [GeneratedRegex("^-?(0|[1-9][0-9]*)(\\.[0-9]+)?([eE][+-]?[0-9]+)?\\z", RegexOptions.CultureInvariant)]
    private static partial Regex JsonNumber();
}
