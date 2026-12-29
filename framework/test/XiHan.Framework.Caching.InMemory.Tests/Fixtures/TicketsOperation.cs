// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Operations;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.InMemory.Tests.Fixtures;

/// <summary>
/// 取号操作
/// </summary>
/// <remarks>
/// 每执行一次号码加一；取号人为 <c>fail</c> 时计一次执行后返回冲突，为 <see cref="Unencodable"/> 时计一次执行后成功、交回的名字是一个孤立的代理项（写不出）。同一实现登记在 <c>tickets.create</c> 与 <c>tickets.update</c> 下
/// </remarks>
internal sealed class TicketsOperation(TicketCounter counter) : IOperation<TicketRequest, TicketReply>
{
    /// <summary>
    /// 让操作交回写不出的响应的取号人
    /// </summary>
    public const string Unencodable = "unencodable";

    /// <summary>
    /// 让操作在自己的调用里再执行 <see cref="TicketsFeature.Update"/> 的取号人
    /// </summary>
    public const string Nested = "nested";

    /// <inheritdoc />
    public async ValueTask<Result<TicketReply>> HandleAsync(TicketRequest request, InvocationContext context)
    {
        var number = counter.Next();
        if (request.Name == Nested)
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(new TicketRequest("inner"), TicketsJsonContext.Default.TicketRequest);
            var inner = await context.Services.GetRequiredService<IOperationInvoker>().ExecuteAsync(context, new OperationRequest(TicketsFeature.Update, payload));
            return new TicketReply(number, JsonSerializer.Deserialize(inner.Payload.Span, TicketsJsonContext.Default.TicketReply)!.Name);
        }

        return request.Name switch
        {
            "fail" => Error.Conflict("TICKETS_CONFLICT_001", "tickets.ticket.rejected"),
            // 请求本身合法、处理器成功，只有响应写不出：孤立的代理项编不成 UTF-8（RFC-0001「写出与转交」）
            Unencodable => Result.Success(new TicketReply(number, "\uD800")),
            _ => Result.Success(new TicketReply(number, request.Name)),
        };
    }
}
