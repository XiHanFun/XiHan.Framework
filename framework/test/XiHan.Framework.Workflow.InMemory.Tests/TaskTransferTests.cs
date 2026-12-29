// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Testing;
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Tasks;

namespace XiHan.Framework.Workflow.InMemory.Tests;

/// <summary>
/// 转办的入参校验
/// </summary>
public sealed class TaskTransferTests
{
    [Fact]
    public async Task TransferWithoutATarget_SaysThatTheTargetIsMissing()
    {
        await using var host = await TestHost.StartAsync(
            static b => b.UseFeature<InMemoryWorkflowFeature>(),
            [new($"{InMemoryWorkflowOptions.ConfigurationSection}:PollIntervalSeconds", "3600")]);
        await using var scope = host.Services.CreateAsyncScope();

        var transferred = await scope.ServiceProvider.GetRequiredService<IWorkflowTaskService>().TransferAsync(new UserTaskTransfer("task", "alice") { TargetAssigneeId = " " }, CancellationToken.None);

        Assert.Equal((WorkflowErrors.InputInvalid, WorkflowMessages.TaskTransferTargetMissing), (transferred.Error?.Code, transferred.Error?.MessageKey));
    }
}
