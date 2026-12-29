// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;
using XiHan.Framework.Workflow.Database.Polling;

namespace XiHan.Framework.Workflow.Database.Tests;

/// <summary>
/// 按节点角色轮询到期书签（数据库实现）
/// </summary>
/// <remarks>
/// 没有 worker 角色的节点不起轮询循环，周期什么也不做、从不拿轮询领导权，领导权留给 worker 节点（RFC-0021「能力」，ADR-0370）。周期由用例直接调用
/// </remarks>
public sealed class NodeRolePollingTests
{
    [Fact]
    public async Task HttpOnlyNode_NeitherLoopsNorTakesThePollerLeadership()
    {
        var logs = new LogCapture();
        await using var database = new SqliteDatabase();
        var host = await database.StartHostAsync(
            [new("XiHan:Hosting:Roles:0", NodeRoles.Http)],
            services => services.AddSingleton<ILoggerFactory>(logs));
        var loop = host.Services.GetRequiredService<DueBookmarkPollingLoop>();

        Assert.True(host.App.State.IsServing());
        Assert.False(loop.IsRunning);
        Assert.Equal(0, await loop.RunCycleAsync(CancellationToken.None));
        Assert.False(loop.IsLeader);
        Assert.Contains(logs.Entries, static entry => entry.Category.EndsWith(nameof(DueBookmarkPollingLoop), StringComparison.Ordinal) && entry.Level == LogLevel.Information && entry.Message.Contains("'worker'", StringComparison.Ordinal));

        // 领导权一直空着：另一个（worker）节点随时拿得到
        var worker = new PollerLeadership(host.Services, host.Services.GetRequiredService<DatabaseWorkflowOptions>() with { HolderId = "node-2" }, TimeProvider.System, logs);
        Assert.True(await worker.TryHoldAsync(CancellationToken.None));
        await worker.ReleaseAsync(CancellationToken.None);
    }

    [Fact]
    public async Task WorkerNode_LoopsAndTakesThePollerLeadershipAsBefore()
    {
        var logs = new LogCapture();
        await using var database = new SqliteDatabase();
        var host = await database.StartHostAsync(
            [new("XiHan:Hosting:Roles:0", NodeRoles.Worker)],
            services => services.AddSingleton<ILoggerFactory>(logs));
        var loop = host.Services.GetRequiredService<DueBookmarkPollingLoop>();

        Assert.True(loop.IsRunning);
        await loop.RunCycleAsync(CancellationToken.None);
        Assert.True(loop.IsLeader);
        Assert.DoesNotContain(logs.Entries, static entry => entry.Category.EndsWith(nameof(DueBookmarkPollingLoop), StringComparison.Ordinal) && entry.Message.Contains("'worker'", StringComparison.Ordinal));
    }
}
