// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Protocols.Http.Tests.Fixtures;

/// <summary>
/// 处理器成功之后提交失败的 Transaction 阶段替身
/// </summary>
/// <remarks>
/// 后续阶段都结束、调用还是成功时把结果换成冲突，与工作单元提交时才暴露的冲突一样
/// </remarks>
internal sealed class FailingCommit : IPipelineMiddleware
{
    /// <summary>
    /// 替身换上的错误码
    /// </summary>
    public const string Code = "ORDERS_CONFLICT_001";

    /// <summary>
    /// 在 Transaction 阶段挂上本替身的特性
    /// </summary>
    public static StubFeature Feature() => new(TestManifests.Create("xihan.test.failing-commit"))
    {
        OnConfigure = static context => context.AddMiddleware<FailingCommit>(PipelineStage.Transaction),
    };

    /// <inheritdoc />
    public async ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        await nextStep(context).ConfigureAwait(false);

        // 只替换成功的结果：处理器已经失败的调用照原样结束
        if (context.FindOutcome().ValueOr(Result.Success()).IsSuccess)
        {
            context.SetOutcome(Error.Conflict(Code, "orders.order.taken"));
        }
    }
}
