// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Pipeline;

/// <summary>
/// 管道中处理一次调用的中间件
/// </summary>
/// <remarks>
/// 中间件从调用作用域的服务提供器解析，可以是单例或作用域生命周期
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public interface IPipelineMiddleware
{
    /// <summary>
    /// 执行中间件逻辑并按需调用管道中的下一步
    /// </summary>
    /// <param name="context">当前调用的上下文</param>
    /// <param name="nextStep">管道中的下一步</param>
    ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep);
}
