// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Security.Abstractions.Authentication;

/// <summary>
/// 把某一方案的凭据变成主体
/// </summary>
/// <remarks>
/// 基础设施失败抛异常；凭据无效以 <see cref="SecurityErrors.InvalidCredential"/> 返回
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public interface ICredentialHandler
{
    /// <summary>
    /// 处理的方案
    /// </summary>
    string Scheme { get; }

    /// <summary>
    /// 认证
    /// </summary>
    /// <remarks>
    /// 取消与截止时间在 <see cref="InvocationContext.CancellationToken"/> 上，与操作的处理器、作业一样不另传令牌（ADR-0263）
    /// </remarks>
    /// <param name="credential">协议层提取的凭据，方案与本处理器一致</param>
    /// <param name="context">调用上下文</param>
    /// <returns>认证出的主体；凭据无效时为对应的错误</returns>
    ValueTask<Result<Principal>> AuthenticateAsync(AuthenticationCredential credential, InvocationContext context);
}
