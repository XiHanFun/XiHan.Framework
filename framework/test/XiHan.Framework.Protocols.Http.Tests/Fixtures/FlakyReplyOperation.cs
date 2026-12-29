// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Http.Tests.Fixtures;

/// <summary>
/// 回 <see cref="FlakyReply"/> 的测试操作
/// </summary>
internal sealed class FlakyReplyOperation : IOperation<OrderReportRequest, FlakyReply>
{
    /// <summary>
    /// 操作 ID：按约定走 <c>POST /flaky-replies</c>
    /// </summary>
    public const string Id = "flaky-replies.create";

    /// <inheritdoc />
    public ValueTask<Result<FlakyReply>> HandleAsync(OrderReportRequest request, InvocationContext context)
        => ValueTask.FromResult(Result.Success(new FlakyReply(request.Name ?? "-")));
}
