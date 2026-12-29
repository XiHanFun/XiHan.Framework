// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Abstractions.Storage;

namespace XiHan.Framework.Workflow.InMemory.Tests;

/// <summary>
/// 按节点角色轮询到期书签
/// </summary>
/// <remarks>
/// 没有 worker 角色的节点不起轮询循环，周期什么也不做；手动调用的轮询不看角色（RFC-0021「能力」，ADR-0370）。扫描钩子记下每次扫描的分区，周期由用例直接调用
/// </remarks>
public sealed class NodeRolePollingTests
{
    [Fact]
    public async Task HttpOnlyNode_NeitherLoopsNorCycles_ButManualPollingStillScans()
    {
        var logs = new LogCapture();
        var scanned = new List<string?>();
        await using var host = await StartAsync(NodeRoles.Http, logs, scanned);
        var poller = host.Services.GetRequiredService<DueBookmarkPoller>();

        Assert.True(host.App.State.IsServing());
        Assert.False(poller.IsRunning);
        Assert.Equal(0, await poller.RunCycleAsync(10, CancellationToken.None));
        Assert.Empty(scanned);
        Assert.Contains(logs.Entries, static entry => entry.Category.EndsWith(nameof(DueBookmarkPoller), StringComparison.Ordinal) && entry.Level == LogLevel.Information && entry.Message.Contains("'worker'", StringComparison.Ordinal));

        // 手动调用是应用的显式动作，照常扫描
        Assert.Equal(0, await poller.PollOnceAsync(10, CancellationToken.None));
        Assert.Equal([null], scanned);
    }

    [Fact]
    public async Task WorkerNode_LoopsAndCyclesAsBefore()
    {
        var logs = new LogCapture();
        var scanned = new List<string?>();
        await using var host = await StartAsync(NodeRoles.Worker, logs, scanned);
        var poller = host.Services.GetRequiredService<DueBookmarkPoller>();

        Assert.True(poller.IsRunning);
        await poller.RunCycleAsync(10, CancellationToken.None);
        Assert.Contains(null, scanned);
        Assert.DoesNotContain(logs.Entries, static entry => entry.Category.EndsWith(nameof(DueBookmarkPoller), StringComparison.Ordinal) && entry.Message.Contains("'worker'", StringComparison.Ordinal));
    }

    /// <summary>
    /// 启动只承担给定角色的内存工作流宿主
    /// </summary>
    /// <remarks>
    /// 内置循环一小时一个刻度：扫描只来自用例直接调用的周期
    /// </remarks>
    /// <param name="role">本节点唯一的角色</param>
    /// <param name="logs">日志</param>
    /// <param name="scanned">记下每次扫描的分区</param>
    private static Task<TestHost> StartAsync(string role, LogCapture logs, List<string?> scanned)
        => TestHost.StartAsync(
            static b => b.UseFeature<InMemoryWorkflowFeature>(),
            [new("XiHan:Hosting:Roles:0", role), new("XiHan:Workflow:InMemory:PollIntervalSeconds", "3600")],
            services =>
            {
                services.AddSingleton<ILoggerFactory>(logs);
                services.AddSingleton<IWorkflowBookmarkStore>(sp => new ScanHookBookmarkStore(sp.GetRequiredService<InMemoryWorkflowBookmarkStore>(), tenantId =>
                {
                    lock (scanned)
                    {
                        scanned.Add(tenantId);
                    }

                    return ValueTask.CompletedTask;
                }));
            });
}
