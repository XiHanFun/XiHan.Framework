// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Protocols.Webhooks.Tests.Fixtures;

/// <summary>
/// 让后台处理停在派发里的闸门
/// </summary>
/// <remarks>
/// 单例；<see cref="Entered"/> 在第一次派发开始时完成，派发等 <see cref="Release"/> 之后才返回
/// </remarks>
internal sealed class ReceiverGate
{
    /// <summary>
    /// 放行信号
    /// </summary>
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// 进入派发的信号
    /// </summary>
    private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// 第一次派发开始时完成
    /// </summary>
    public Task Entered => _entered.Task;

    /// <summary>
    /// 派发进门：记下进入，等放行
    /// </summary>
    public Task PassAsync(CancellationToken cancellationToken)
    {
        _entered.TrySetResult();
        return _released.Task.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// 放行
    /// </summary>
    public void Release() => _released.TrySetResult();
}
