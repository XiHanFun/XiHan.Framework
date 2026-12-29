// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Plugins.OutOfProcess.Tests.Fixtures;

/// <summary>
/// 宿主侧的操作：回显调用方主体与截止时间
/// </summary>
/// <remarks>
/// 供插件回调测试断言身份与插件转交的截止时间
/// </remarks>
internal sealed class PingOperation : IOperation<PingRequest, PingResponse>
{
    /// <inheritdoc />
    public ValueTask<Result<PingResponse>> HandleAsync(PingRequest request, InvocationContext context)
    {
        var principal = context.GetSecurity().Principal;
        return ValueTask.FromResult(Result.Success(new PingResponse(request.Name, principal.Id ?? "-", principal.AuthenticationScheme, context.Deadline)));
    }
}
