// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Tests.Fixtures;

/// <summary>
/// 把请求原样作为响应交回的操作
/// </summary>
internal sealed class MeasureOperation : IOperation<MeasureRequest, MeasureRequest>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "measures.echo";

    /// <inheritdoc />
    public ValueTask<Result<MeasureRequest>> HandleAsync(MeasureRequest request, InvocationContext context)
        => ValueTask.FromResult(Result.Success(request));
}
