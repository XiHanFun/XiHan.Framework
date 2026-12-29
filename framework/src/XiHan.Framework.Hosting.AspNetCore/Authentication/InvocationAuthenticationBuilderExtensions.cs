// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Hosting.AspNetCore.Authentication;

/// <summary>
/// 登记认证方案 <c>XiHan</c>
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public static class InvocationAuthenticationBuilderExtensions
{
    /// <summary>
    /// 登记认证方案 <see cref="InvocationAuthenticationDefaults.AuthenticationScheme"/>
    /// </summary>
    /// <remarks>
    /// 不设为缺省方案：端点经 <c>RequireAuthorization</c> 的策略或 <c>[Authorize(AuthenticationSchemes = "XiHan")]</c> 选用它。可多次调用：方案只登记一次，各次的 <paramref name="configure"/> 依次生效（如各模块各加自己的查询串令牌路径）。宿主须在映射这些端点前 <c>UseAuthentication()</c> / <c>UseAuthorization()</c>
    /// </remarks>
    /// <param name="builder">认证构建器</param>
    /// <param name="configure">对方案选项的设置；为 <see langword="null"/> 时不改选项</param>
    /// <returns>传入的认证构建器，供链式调用</returns>
    public static AuthenticationBuilder AddXiHan(this AuthenticationBuilder builder, Action<InvocationAuthenticationOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        // 同名方案只能登记一次，已登记过就跳过
        if (!builder.Services.Any(static d => d.ServiceType == typeof(InvocationAuthenticationHandler)))
        {
            builder.AddScheme<InvocationAuthenticationOptions, InvocationAuthenticationHandler>(InvocationAuthenticationDefaults.AuthenticationScheme, displayName: null, configureOptions: null);
        }

        // 每次调用的设置都累加在同一个方案的选项上
        if (configure is not null)
        {
            builder.Services.Configure(InvocationAuthenticationDefaults.AuthenticationScheme, configure);
        }

        return builder;
    }
}
