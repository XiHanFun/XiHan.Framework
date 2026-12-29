// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Plugins.OutOfProcess.Tests.Fixtures;

/// <summary>
/// 一直等到被取消的宿主侧操作（最多 30 秒）
/// </summary>
/// <remarks>
/// 插件经 <c>echoes.relay</c> 回调它，插件调用因此一直在进行，用例可以在调用中途触发截止时间或取消
/// </remarks>
internal sealed class WaitOperation(CancellationProbe probe) : IOperation<PingRequest, PingResponse>
{
    /// <inheritdoc />
    public async ValueTask<Result<PingResponse>> HandleAsync(PingRequest request, InvocationContext context)
    {
        await probe.WaitAsync(TimeSpan.FromSeconds(30), context.CancellationToken).ConfigureAwait(false);
        return Result.Success(new PingResponse(request.Name, string.Empty, null, context.Deadline));
    }
}
