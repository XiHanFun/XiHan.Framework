// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Data.Sqlite;
using XiHan.Framework.Scheduling.Abstractions;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Abstractions.Storage;
using XiHan.Framework.Scheduling.Database.Entities;

namespace XiHan.Framework.Scheduling.Database.Tests;

/// <summary>
/// 两个节点同时改同一条运行记录
/// </summary>
/// <remarks>
/// 一个节点读到运行中、还没写回时，另一个节点的写入先提交：后写的一方必须按新状态重新判断，不能把旧状态整行写回去。每种持久化实现派生一个，同一组用例都要过
/// </remarks>
public abstract class RunRecordRaceSuite
{
    /// <summary>
    /// 各用例的作业名，每个用例一个库，互不影响
    /// </summary>
    private static readonly JobName _job = new("db.race");

    [Fact]
    public async Task Cancel_RacingWithCompletion_DoesNotBringTheRunBack()
    {
        await using var database = new SqliteDatabase();
        var (slow, fast, gap) = await StartNodesAsync(database);
        var run = await BeginAsync(slow);

        // 取消请求读到运行中之后，运行所在的节点写回了成功
        gap.Arm(async () => Assert.Null((await fast.CompleteRunAsync(Completed(run), CancellationToken.None)).Error));
        var cancel = Assert.Single(await slow.RequestCancelAsync([run.Id], CancellationToken.None));

        Assert.True(gap.Fired);
        Assert.Equal(SchedulingErrors.RunNotFound, cancel.Error?.Code);
        var stored = await SingleRunAsync(slow);
        Assert.Equal((JobRunState.Succeeded, false), (stored.State, stored.CancelRequested));
        Assert.Empty((await slow.ListRunningRunsAsync(_job, CancellationToken.None)).ValueOrThrow());
    }

    [Fact]
    public async Task Completion_RacingWithCancel_StillCompletes()
    {
        await using var database = new SqliteDatabase();
        var (slow, fast, gap) = await StartNodesAsync(database);
        var run = await BeginAsync(slow);

        // 写回结果的途中另一个节点打上取消标记：重读后照样写成结束
        gap.Arm(async () => Assert.Null(Assert.Single(await fast.RequestCancelAsync([run.Id], CancellationToken.None)).Error));
        Assert.Null((await slow.CompleteRunAsync(Completed(run), CancellationToken.None)).Error);

        Assert.True(gap.Fired);
        Assert.Equal(JobRunState.Succeeded, (await SingleRunAsync(slow)).State);
        Assert.Null((await slow.FindJobAsync(_job, CancellationToken.None)).ValueOrThrow().ValueOrThrow().ActiveRunId);
    }

    [Fact]
    public async Task Recovery_RacingWithCompletion_KeepsTheResult()
    {
        await using var database = new SqliteDatabase();
        var (slow, fast, gap) = await StartNodesAsync(database);
        var run = await BeginAsync(slow);

        // 被判失联的节点其实还活着，恰好这时写回了成功：不能再改成丢失，否则要求恢复的作业会重跑一次
        gap.Arm(async () => Assert.Null((await fast.CompleteRunAsync(Completed(run), CancellationToken.None)).Error));
        var lost = (await slow.RecoverNodesAsync([run.NodeId], run.StartedAt.AddMinutes(5), CancellationToken.None)).ValueOrThrow();

        Assert.True(gap.Fired);
        Assert.Empty(lost);
        Assert.Equal(JobRunState.Succeeded, (await SingleRunAsync(slow)).State);
    }

    [Fact]
    public async Task Recovery_RacingWithCancel_StillMarksTheRunLost()
    {
        await using var database = new SqliteDatabase();
        var (slow, fast, gap) = await StartNodesAsync(database);
        var run = await BeginAsync(slow);

        // 标记丢失的途中有人请求取消：记录仍在运行中，重读后照样标为丢失，否则节点除名后再没有人收这条运行
        gap.Arm(async () => Assert.Null(Assert.Single(await fast.RequestCancelAsync([run.Id], CancellationToken.None)).Error));
        var lost = (await slow.RecoverNodesAsync([run.NodeId], run.StartedAt.AddMinutes(5), CancellationToken.None)).ValueOrThrow();

        Assert.True(gap.Fired);
        Assert.Equal(run.Id, Assert.Single(lost).Id);
        Assert.Equal(JobRunState.Lost, (await SingleRunAsync(slow)).State);
        Assert.Null((await slow.FindJobAsync(_job, CancellationToken.None)).ValueOrThrow().ValueOrThrow().ActiveRunId);
    }

    [Fact]
    public async Task RowsWrittenBeforeTheStampColumn_CanStillBeCancelledAndCompleted()
    {
        await using var database = new SqliteDatabase();
        var (store, _, _) = await StartNodesAsync(database);
        var run = await BeginAsync(store);
        // 升级时新加的列对已有的行是空值
        await using (var connection = new SqliteConnection(database.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"UPDATE {nameof(JobRunEntity)} SET {nameof(JobRunEntity.ConcurrencyStamp)} = NULL";
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        Assert.Null(Assert.Single(await store.RequestCancelAsync([run.Id], CancellationToken.None)).Error);
        Assert.Null((await store.CompleteRunAsync(Completed(run), CancellationToken.None)).Error);
        Assert.Equal(JobRunState.Succeeded, (await SingleRunAsync(store)).State);
    }

    /// <summary>
    /// 启动共用一个库的两个节点，前一个带读后间隙
    /// </summary>
    /// <param name="database">两个节点共用的库</param>
    /// <returns>读后会停下的存储、插队写入的存储与两者之间的间隙</returns>
    private protected abstract Task<(IJobStore Slow, IJobStore Fast, ReadGap Gap)> StartNodesAsync(SqliteDatabase database);

    /// <summary>
    /// 登记作业并独占开始一次运行
    /// </summary>
    /// <param name="store">存储</param>
    /// <returns>运行中的记录，所在节点没有心跳行</returns>
    private static async Task<JobRunRecord> BeginAsync(IJobStore store)
    {
        Assert.Null((await store.SaveJobsAsync([new JobRecord { Name = _job, JobTypeName = "t" }], CancellationToken.None)).Error);
        var now = new DateTimeOffset(2026, 12, 19, 8, 0, 0, TimeSpan.Zero);
        var run = new JobRunRecord { Id = JobRun.NewId(), Job = _job, NodeId = "node-running", ScheduledAt = now, StartedAt = now, State = JobRunState.Running };
        Assert.True((await store.TryBeginRunAsync(run, true, CancellationToken.None)).ValueOrThrow());
        return run;
    }

    /// <summary>
    /// 同一次运行成功结束后的记录
    /// </summary>
    /// <param name="run">运行中的记录</param>
    /// <returns>状态为成功的新记录</returns>
    private static JobRunRecord Completed(JobRunRecord run) => new()
    {
        Id = run.Id,
        Job = run.Job,
        NodeId = run.NodeId,
        ScheduledAt = run.ScheduledAt,
        StartedAt = run.StartedAt,
        CompletedAt = run.StartedAt.AddSeconds(1),
        State = JobRunState.Succeeded,
    };

    /// <summary>
    /// 读出库里唯一的一条运行记录
    /// </summary>
    /// <param name="store">存储</param>
    /// <returns>运行记录</returns>
    private static async Task<JobRunRecord> SingleRunAsync(IJobStore store)
        => Assert.Single((await store.ListRunsAsync(new JobRunQuery { Job = _job }, CancellationToken.None)).ValueOrThrow());
}
