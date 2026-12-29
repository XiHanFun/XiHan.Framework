// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Storage;

namespace XiHan.Framework.Workflow.Conformance.Engine;

/// <summary>
/// 把实例锁请求报告给探针的锁装饰器
/// </summary>
/// <remarks>
/// 报告之后原样转给 Provider 的锁，等待与超时语义不变
/// </remarks>
/// <param name="inner">Provider 的实例锁</param>
/// <param name="probe">固定两个启动先后的探针</param>
internal sealed class ObservedInstanceLock(IWorkflowInstanceLock inner, StartRaceProbe probe) : IWorkflowInstanceLock
{
    /// <inheritdoc />
    public ValueTask<Result<IAsyncDisposable>> AcquireAsync(string instanceId, CancellationToken cancellationToken)
    {
        probe.OnLockRequested();
        return inner.AcquireAsync(instanceId, cancellationToken);
    }
}
