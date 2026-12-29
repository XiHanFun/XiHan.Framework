// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Auditing.Abstractions.Pipeline;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Auditing.Abstractions;

/// <summary>
/// 审计 Provider 装配时的公共步骤
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public static class AuditingFeatureContextExtensions
{
    /// <summary>
    /// 注册消息目录与选项（从 <c>XiHan:Auditing</c> 读取）
    /// </summary>
    /// <remarks>
    /// 并把 <see cref="AuditMiddleware"/> 挂到 Observe 阶段末尾。被选中提供 <c>auditing.trail</c> 的 Provider 在注册接收器后调用一次
    /// </remarks>
    /// <param name="context">当前特性的配置上下文</param>
    /// <returns>传入的 <paramref name="context"/>，便于链式调用</returns>
    public static FeatureContext AddAuditing(this FeatureContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Services.AddMessageCatalog(AuditingMessages.Catalog);
        context.Services.AddSingleton(AuditingOptions.FromConfiguration(context.Configuration));
        return context.AddMiddleware<AuditMiddleware>(PipelineStage.Observe, Placement.End);
    }
}
