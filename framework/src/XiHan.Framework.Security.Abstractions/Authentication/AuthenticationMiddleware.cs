// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Security.Abstractions.Authentication;

/// <summary>
/// Authenticate 阶段的中间件
/// </summary>
/// <remarks>
/// 没有凭据则保持匿名；有凭据则交给方案匹配的 <see cref="ICredentialHandler"/>，成功写入主体，失败以结果返回；<see cref="SecurityOptions.RequireAuthentication"/> 为真时拒绝匿名调用
/// </remarks>
/// <param name="options">安全选项</param>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class AuthenticationMiddleware(SecurityOptions options) : IPipelineMiddleware
{
    /// <summary>
    /// 安全选项
    /// </summary>
    /// <remarks>
    /// 决定是否拒绝匿名调用
    /// </remarks>
    private readonly SecurityOptions _options = options ?? throw new ArgumentNullException(nameof(options));

    /// <inheritdoc />
    public async ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(nextStep);

        // 先按凭据认证：没有凭据就保持匿名，是否放行交给下游的授权策略
        if (context.FindCredential().TryGetValue(out var credential))
        {
            var handler = FindHandler(context, credential.Scheme);
            // 没有处理器认识这个方案：以错误结束调用，不当成匿名放行
            if (handler is null)
            {
                context.SetOutcome(Error.Validation(SecurityErrors.UnsupportedScheme, SecurityMessages.UnsupportedScheme, MessageArguments.Of(("scheme", credential.Scheme))));
                return;
            }

            var authenticated = await handler.AuthenticateAsync(credential, context).ConfigureAwait(false);
            // 凭据无效或过期：以处理器的错误结束调用
            if (!authenticated.TryGetValue(out var principal))
            {
                context.SetOutcome(authenticated.ToResult());
                return;
            }

            // 认证成功：换上新的主体，已有的租户保留
            context.SetSecurity(new SecurityContext { Principal = principal, Tenant = context.GetSecurity().Tenant });
        }

        // 认证之后再检查全局要求：匿名在此被拒，与按策略判定的授权分离
        if (_options.RequireAuthentication && !context.GetSecurity().Principal.IsAuthenticated)
        {
            context.SetOutcome(Error.Denied(SecurityErrors.NotAuthenticated, SecurityMessages.AuthenticationRequired));
            return;
        }

        await nextStep(context).ConfigureAwait(false);
    }

    /// <summary>
    /// 在已注册的处理器里按方案名（不区分大小写）找第一个匹配者
    /// </summary>
    /// <remarks>
    /// 没有返回 <see langword="null"/>
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <param name="scheme">凭据的方案名</param>
    /// <returns>匹配的处理器；没有时为 <see langword="null"/></returns>
    private static ICredentialHandler? FindHandler(InvocationContext context, string scheme)
    {
        // 方案名不分大小写，先注册的优先
        foreach (var handler in context.Services.GetServices<ICredentialHandler>())
        {
            if (string.Equals(handler.Scheme, scheme, StringComparison.OrdinalIgnoreCase))
            {
                return handler;
            }
        }

        return null;
    }
}
