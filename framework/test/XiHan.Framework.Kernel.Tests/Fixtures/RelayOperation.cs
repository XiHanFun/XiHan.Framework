// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Tests.Fixtures;

/// <summary>
/// 在自己的调用里先后以载荷与类型化两种方式执行回声操作，交回两次的回声
/// </summary>
internal sealed class RelayOperation : IOperation<EchoRequest, EchoResponse>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "relays.create";

    /// <inheritdoc />
    public async ValueTask<Result<EchoResponse>> HandleAsync(EchoRequest request, InvocationContext context)
    {
        var invoker = context.Services.GetRequiredService<IOperationInvoker>();
        var raw = await invoker.ExecuteAsync(context, new OperationRequest(EchoOperation.Id, Encoding.UTF8.GetBytes("""{"text":"raw"}""")));
        var typed = await invoker.ExecuteAsync<EchoRequest, EchoResponse>(context, EchoOperation.Id, new EchoRequest("typed"));
        return raw.IsSuccess ? new EchoResponse($"{request.Text}|{Encoding.UTF8.GetString(raw.Payload.Span)}|{typed.ValueOrThrow().Echo}", context.TraceId) : raw.Error!;
    }
}
