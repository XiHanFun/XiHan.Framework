// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Protocols.Http.Tests.Fixtures;

/// <summary>
/// 处理器结束之后才写响应头的 Transaction 阶段替身
/// </summary>
/// <remarks>
/// 响应已经开始写出时响应头是只读的，替身据此看出成功响应是不是在 Transaction 阶段结束之后才写出
/// </remarks>
internal sealed class HeaderAfterHandle : IPipelineMiddleware
{
    /// <summary>
    /// 替身写的响应头
    /// </summary>
    public const string Header = "x-after-handle";

    /// <summary>
    /// 在 Transaction 阶段挂上本替身的特性
    /// </summary>
    public static StubFeature Feature() => new(TestManifests.Create("xihan.test.header-after-handle"))
    {
        OnConfigure = static context => context.AddMiddleware<HeaderAfterHandle>(PipelineStage.Transaction),
    };

    /// <inheritdoc />
    public async ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        await nextStep(context).ConfigureAwait(false);

        // 响应已开始时不写：用例以响应里没有这个头判定端点在 Handle 阶段就写出了
        var response = context.Services.GetRequiredService<IHttpContextAccessor>().HttpContext!.Response;
        if (!response.HasStarted)
        {
            response.Headers[Header] = "1";
        }
    }
}
