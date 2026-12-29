// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Kernel.Operations;

/// <summary>
/// 上下文里的操作执行到了哪一步
/// </summary>
/// <remarks>
/// 随操作描述放在上下文里，没有时是还没开始执行。调用器据此分清 <see cref="IOperationInvoker"/> 的 <c>ExecuteAsync</c> 是执行这次调用自己的操作，还是在它之内另外执行一个
/// </remarks>
internal sealed class OperationProgress
{
    /// <summary>
    /// 只有这里的三个实例
    /// </summary>
    private OperationProgress()
    {
    }

    /// <summary>
    /// 处理器正在执行
    /// </summary>
    public static OperationProgress Running { get; } = new();

    /// <summary>
    /// 这次调用自己的操作已经执行完
    /// </summary>
    public static OperationProgress Completed { get; } = new();

    /// <summary>
    /// 调用本身不是操作调用，留下的是其中执行过的一个操作
    /// </summary>
    /// <remarks>
    /// 之后再执行别的操作时由后一个取代，不恢复
    /// </remarks>
    public static OperationProgress Detached { get; } = new();
}
