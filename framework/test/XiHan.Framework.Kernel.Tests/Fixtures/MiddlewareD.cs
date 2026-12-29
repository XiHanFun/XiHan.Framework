// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Tests.Fixtures;

/// <summary>
/// 什么都不做、无依赖的中间件 D，用于只关心排序与注册而不关心执行的测试
/// </summary>
internal sealed class MiddlewareD : IPipelineMiddleware
{
    /// <summary>
    /// 直接调用下一步
    /// </summary>
    public ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep) => nextStep(context);
}
