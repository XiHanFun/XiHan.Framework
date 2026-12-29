// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Hosting.AspNetCore.Endpoints;

/// <summary>
/// 操作端点交给宿主在管道结束之后写出的成功响应
/// </summary>
/// <remarks>
/// 端点在 Handle 阶段执行并编码响应，编码失败仍是这次调用的失败、随 Transaction 阶段回滚；编码好的正文放在调用上下文里，
/// <c>UseXiHan()</c> 等 Transaction 阶段的派发与提交都结束、调用仍是成功时才用端点的 <see cref="OperationResponseWriter"/> 写出（ADR-0375）
/// </remarks>
internal static class PendingOperationResponse
{
    /// <summary>
    /// 编码好的响应正文的上下文键
    /// </summary>
    private static readonly ContextItemKey<ReadOnlyMemory<byte>> _key = new("xihan.http.pending-response");

    /// <summary>
    /// 放下编码好的响应正文
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <param name="payload">编码好的响应正文</param>
    public static void Hold(InvocationContext context, ReadOnlyMemory<byte> payload) => context.Set(_key, payload);

    /// <summary>
    /// 查找端点放下的响应正文
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>响应正文；端点没有放下时无值</returns>
    public static Maybe<ReadOnlyMemory<byte>> Find(InvocationContext context) => context.Find(_key);
}
