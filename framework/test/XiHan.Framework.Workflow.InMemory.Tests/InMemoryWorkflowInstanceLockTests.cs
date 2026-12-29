// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Workflow.Abstractions;

namespace XiHan.Framework.Workflow.InMemory.Tests;

/// <summary>
/// 进程内实例锁停止时的行为
/// </summary>
public sealed class InMemoryWorkflowInstanceLockTests
{
    [Fact]
    public async Task InstanceLock_HeldWhileTheLockIsDisposed_ReleasesWithoutThrowing()
    {
        var locks = new InMemoryWorkflowInstanceLock(new WorkflowOptions());
        var held = (await locks.AcquireAsync("instance", CancellationToken.None)).ValueOrThrow();

        locks.Dispose();
        await held.DisposeAsync();

        Assert.Equal(0, locks.ActiveCount);
    }
}
