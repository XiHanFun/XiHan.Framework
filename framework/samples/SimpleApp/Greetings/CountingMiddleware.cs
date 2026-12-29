// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace SimpleApp.Greetings;

/// <summary>
/// 计数中间件：每次调用经过 Observe 阶段时把计数加一，然后放行
/// </summary>
/// <param name="counter">计数服务</param>
public sealed class CountingMiddleware(GreetingCounter counter) : IPipelineMiddleware
{
    /// <summary>
    /// 先计数再调用下一步
    /// </summary>
    /// <remarks>
    /// 不改变调用结果
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <param name="nextStep">管道的下一步</param>
    public async ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        counter.Increment();
        await nextStep(context);
    }
}
