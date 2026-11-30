// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.MultiTenancy.Abstractions.Tenants;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Abstractions.Storage;

namespace XiHan.Framework.Workflow.Abstractions.Engine;

/// <summary>
/// 到期书签轮询
/// </summary>
/// <remarks>
/// 覆盖平台与每个租户的分区：每个周期从租户目录（<see cref="ITenantStore"/>，装配了多租户时）取启用的租户，逐个分区取到期书签，合并后按到期时间取一批，逐条在以书签租户开的调用里经引擎恢复——每次恢复一个事务，Tenant 阶段为它绑定租户的分片；实例不在运行中的把到期时间后推 <see cref="WorkflowOptions.NotResumableBackoff"/>。停用的租户不轮询，它的到期书签等重新启用后再接续；新租户在它进入租户目录后的下一个周期纳入。Provider 的特性启动时就起循环，但每个周期（<see cref="RunCycleAsync"/>）先看应用是否在服务状态：启动中与排空中管道不接受调用，这时的周期什么也不做、不记日志；周期开始之后才离开服务状态的，某个分区的调用失败时发现应用已不在服务状态，就停下这个周期，剩下的分区不再调用、不记告警。多实例部署时由 Provider 保证只有一个节点在轮询。
/// 本节点没有 <see cref="NodeRoles.Worker"/> 角色时不起循环、周期什么也不做；手动调用的 <see cref="PollOnceAsync"/> 与 <see cref="HousekeepAsync(CancellationToken)"/> 不看角色（RFC-0021「能力」，ADR-0370）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed partial class DueBookmarkPoller : IDisposable
{
    /// <summary>
    /// 根服务提供者
    /// </summary>
    /// <remarks>
    /// 每次扫描、恢复与清理都开新作用域、新调用；租户目录从这里取（没有装配多租户时为空）
    /// </remarks>
    private readonly IServiceProvider _services;

    /// <summary>
    /// 选项
    /// </summary>
    private readonly WorkflowOptions _options;

    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 日志工厂：每次启动新建的循环用它记周期的意外
    /// </summary>
    private readonly ILoggerFactory _loggerFactory;

    /// <summary>
    /// 同一时刻只有一次轮询在跑（定时触发与手动触发互斥）
    /// </summary>
    private readonly SemaphoreSlim _polling = new(1, 1);

    /// <summary>
    /// 轮询循环
    /// </summary>
    /// <remarks>
    /// 间隔与批量由 <see cref="StartAsync"/> 给出，每次启动新建；非空表示在轮询。两轮的周期即使短暂重叠，也由 <see cref="_polling"/> 串行
    /// </remarks>
    private BackgroundLoop? _loop;

    /// <summary>
    /// 上次维护时刻
    /// </summary>
    private DateTimeOffset _lastHousekeeping = DateTimeOffset.MinValue;

    /// <summary>
    /// 创建
    /// </summary>
    public DueBookmarkPoller(IServiceProvider services, WorkflowOptions options, TimeProvider clock, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = loggerFactory.CreateLogger<DueBookmarkPoller>();
        _loggerFactory = loggerFactory;
    }

    /// <summary>
    /// 是否在轮询
    /// </summary>
    public bool IsRunning => _loop is not null;

    /// <summary>
    /// 启动循环：每 <paramref name="interval"/> 执行一个周期（<see cref="RunCycleAsync"/>），每次最多恢复 <paramref name="batchSize"/> 条
    /// </summary>
    /// <remarks>
    /// 本节点没有 <see cref="NodeRoles.Worker"/> 角色时不起循环，记一条 Information（ADR-0370）
    /// </remarks>
    public Task StartAsync(TimeSpan interval, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        if (_loop is not null)
        {
            return Task.CompletedTask;
        }

        // 到期书签的推进是后台工作：只在 worker 节点上轮询，其余节点的到期书签留给 worker 节点
        if (!IsWorker)
        {
            LogNotWorker(_logger);
            return Task.CompletedTask;
        }

        _loop = BackgroundLoop.Periodic("workflow.bookmarks", interval, async stopping => await RunCycleAsync(batchSize, stopping).ConfigureAwait(false), _clock, _loggerFactory);
        _loop.Start();
        return Task.CompletedTask;
    }

    /// <summary>
    /// 停止：不再开始新的轮询，等进行中的一次结束
    /// </summary>
    /// <remarks>
    /// 只在 <paramref name="cancellationToken"/> 内等
    /// </remarks>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        var loop = _loop;
        if (loop is null)
        {
            return;
        }

        _loop = null;
        await loop.StopAsync(cancellationToken).ConfigureAwait(false);
        loop.Dispose();
    }

    /// <summary>
    /// 一个周期：轮询一次，到了维护周期再按保留期清理
    /// </summary>
    /// <remarks>
    /// Provider 自己驱动循环时（例如先判定轮询领导权）每个周期调用它。本节点没有 <see cref="NodeRoles.Worker"/> 角色，或应用不在服务状态（启动中、排空中）时直接返回 0，不轮询、不清理、不记日志。周期中途离开服务状态（排空在扫描、恢复或清理进行中开始）时，下一个失败的分区调用就让周期停下：不再调用剩下的分区，这些失败不记告警。返回成功恢复的书签数
    /// </remarks>
    public async ValueTask<int> RunCycleAsync(int batchSize, CancellationToken cancellationToken)
    {
        // 没有 worker 角色的节点从不推进到期书签：Provider 自己驱动的循环与手动调用的周期同样什么也不做
        if (!IsWorker)
        {
            return 0;
        }

        // 与调度引擎一样先看应用状态：不在服务状态时每个分区的调用都会被管道拒绝，按存储不可达逐个告警只是噪声；
        // 这时也不推进维护时刻，进入服务状态后的第一个周期照常清理
        if (!IsServing)
        {
            return 0;
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        var resumed = await PollAsync(batchSize, inCycle: true, cancellationToken).ConfigureAwait(false);
        await HousekeepIfDueAsync(cancellationToken).ConfigureAwait(false);
        return resumed;
    }

    /// <summary>
    /// 轮询一次
    /// </summary>
    /// <remarks>
    /// 逐个分区取最多 <paramref name="batchSize"/> 条到期书签，合并后按到期时间取前 <paramref name="batchSize"/> 条逐条恢复。返回成功恢复的书签数
    /// </remarks>
    public ValueTask<int> PollOnceAsync(int batchSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        return PollAsync(batchSize, inCycle: false, cancellationToken);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _loop?.Dispose();
        _polling.Dispose();
    }

    /// <summary>
    /// 按保留期清理已结束的实例
    /// </summary>
    /// <remarks>
    /// 配置了保留期时逐个分区执行，每个分区分批直到没有可删的。每一批是以该分区租户开的一次调用（一个事务）。返回删掉的实例数
    /// </remarks>
    public ValueTask<int> HousekeepAsync(CancellationToken cancellationToken) => HousekeepAsync(inCycle: false, cancellationToken);

    /// <summary>
    /// 应用当前是否在服务状态
    /// </summary>
    private bool IsServing => _services.GetRequiredService<App>().State.IsServing();

    /// <summary>
    /// 本节点是否承担 worker 角色
    /// </summary>
    /// <remarks>
    /// 构建应用时定下，之后不变；没有配置节点角色时是全部角色
    /// </remarks>
    private bool IsWorker => _services.GetRequiredService<App>().NodeRoles.Has(NodeRoles.Worker);

    /// <summary>
    /// 周期里的一次分区调用失败后，是否该停下这个周期
    /// </summary>
    /// <remarks>
    /// 周期开始时在服务状态、之后才进入排空：剩下的分区调用都会被管道拒绝，按存储不可达逐个告警只是噪声（库并没有不可达）。手动调用（不在周期里）照实告警
    /// </remarks>
    private bool LeftService(bool inCycle) => inCycle && !IsServing;

    /// <summary>
    /// 轮询一次，周期里调用时遇到应用离开服务状态即停下
    /// </summary>
    private async ValueTask<int> PollAsync(int batchSize, bool inCycle, CancellationToken cancellationToken)
    {
        await _polling.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = _clock.GetUtcNow();
            var candidates = new List<WorkflowBookmark>();
            foreach (var tenantId in await PartitionsAsync(cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                // 每个分区一次只读的扫描调用：租户的书签在它自己的库里，Tenant 阶段为这次调用绑定分片
                IReadOnlyList<WorkflowBookmark> due = [];
                var scanned = await InvokeAsync(tenantId, "workflow.poll.scan", async services =>
                {
                    var found = await services.GetRequiredService<IWorkflowBookmarkStore>().DueAsync(tenantId, now, batchSize, cancellationToken).ConfigureAwait(false);
                    if (!found.TryGetValue(out var list))
                    {
                        return found.Error!;
                    }

                    due = list;
                    return Result.Success();
                }, cancellationToken).ConfigureAwait(false);
                if (scanned.IsFailure)
                {
                    // 失败之后才看应用状态，不在每个分区调用之前看：先看再调用之间状态照样会变，而管道拒绝的调用不会有任何写入
                    // 周期中途离开了服务状态就停下，剩下的分区与恢复都会被拒，不再逐个告警；已扫到的书签留给下一个在服务的周期
                    if (LeftService(inCycle))
                    {
                        return 0;
                    }

                    // 一个分区不可达（库连不上、租户校验失败）不能挡住别的分区
                    LogPartitionFailed(_logger, tenantId ?? string.Empty, scanned.Error!.Code);
                    continue;
                }

                candidates.AddRange(due);
            }

            var resumed = 0;
            foreach (var bookmark in candidates.OrderBy(static bookmark => bookmark.DueAt).Take(batchSize))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await ResumeAsync(bookmark, inCycle, cancellationToken).ConfigureAwait(false))
                {
                    resumed++;
                }
                else if (LeftService(inCycle))
                {
                    // 恢复进行中离开了服务状态：剩下的恢复同样会被拒，留给下一个在服务的周期
                    break;
                }
            }

            return resumed;
        }
        finally
        {
            _polling.Release();
        }
    }

    /// <summary>
    /// 按保留期清理，周期里调用时遇到应用离开服务状态即停下
    /// </summary>
    private async ValueTask<int> HousekeepAsync(bool inCycle, CancellationToken cancellationToken)
    {
        if (_options.Retention <= TimeSpan.Zero)
        {
            return 0;
        }

        var purged = 0;
        foreach (var tenantId in await PartitionsAsync(cancellationToken).ConfigureAwait(false))
        {
            while (true)
            {
                var count = 0;
                var result = await InvokeAsync(tenantId, "workflow.poll.housekeep", async services =>
                {
                    var deleted = await services.GetRequiredService<IWorkflowEngine>().PurgeAsync(new WorkflowPurgeRequest { EndedBefore = _clock.GetUtcNow() - _options.Retention }, cancellationToken).ConfigureAwait(false);
                    if (!deleted.TryGetValue(out count))
                    {
                        return deleted.Error!;
                    }

                    return Result.Success();
                }, cancellationToken).ConfigureAwait(false);
                if (result.IsFailure)
                {
                    // 周期中途离开了服务状态：剩下的分区都会被拒，停下且不告警
                    if (LeftService(inCycle))
                    {
                        return purged;
                    }

                    LogPollFailed(_logger, result.Error!.Code);
                    break;
                }

                purged += count;
                if (count < WorkflowInstanceQuery.MaxTake)
                {
                    break;
                }
            }
        }

        return purged;
    }

    /// <summary>
    /// 要覆盖的分区：平台（空）加上租户目录里启用的租户
    /// </summary>
    /// <remarks>
    /// 没有装配多租户时只有平台。租户目录按页读完；读取失败记日志、本周期只覆盖平台，下个周期再试
    /// </remarks>
    private async ValueTask<IReadOnlyList<string?>> PartitionsAsync(CancellationToken cancellationToken)
    {
        var partitions = new List<string?> { null };
        if (_services.GetService<ITenantStore>() is not { } tenants)
        {
            return partitions;
        }

        // 停用的租户不轮询：恢复会在 Tenant 阶段被拒绝，它的到期书签等租户重新启用后再接续。目录逐页读完，不一次取回无界的列表
        var query = new TenantQuery { PageSize = TenantQuery.MaxPageSize, EnabledOnly = true };
        while (true)
        {
            var page = await tenants.ListAsync(query, cancellationToken).ConfigureAwait(false);
            if (!page.TryGetValue(out var listed))
            {
                // 读到一半失败：本周期只覆盖平台，下个周期再试，已经读到的租户也不轮询，免得每个周期覆盖的范围忽大忽小
                LogTenantsFailed(_logger, page.Error!.Code);
                return [null];
            }

            partitions.AddRange(listed.Items.Select(static tenant => tenant.Id));
            if (listed.ContinuationToken is null)
            {
                return partitions;
            }

            query = query with { ContinuationToken = listed.ContinuationToken };
        }
    }

    /// <summary>
    /// 在以书签租户开的一次调用里恢复它
    /// </summary>
    /// <remarks>
    /// 实例不在运行中时在同一调用里（仍持有实例锁）重读书签并把到期时间后推，免得每个周期都碰它。返回是否恢复成功
    /// </remarks>
    private async ValueTask<bool> ResumeAsync(WorkflowBookmark bookmark, bool inCycle, CancellationToken cancellationToken)
    {
        var resumed = false;
        var outcome = await InvokeAsync(bookmark.TenantId, "workflow.poll.resume", async services =>
        {
            var result = await services.GetRequiredService<WorkflowEngine>().ResumeOwnedAsync(bookmark.Id, null, null, cancellationToken).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                resumed = true;
                return Result.Success();
            }

            if (!string.Equals(result.Error!.Code, WorkflowErrors.BookmarkNotResumable, StringComparison.Ordinal))
            {
                return result.Error!;
            }

            // 引擎在锁内发现实例不在运行中后返回：锁仍由本次调用的作用域持有，重读后再写，不会把别人刚消费的书签写回来
            var store = services.GetRequiredService<IWorkflowBookmarkStore>();
            var current = await store.FindAsync(bookmark.TenantId, bookmark.Id, cancellationToken).ConfigureAwait(false);
            if (!current.TryGetValue(out var maybe))
            {
                return current.Error!;
            }

            if (!maybe.TryGetValue(out var deferred))
            {
                return Result.Success();
            }

            deferred.DueAt = _clock.GetUtcNow() + _options.NotResumableBackoff;
            return await store.SaveAsync(bookmark.TenantId, [deferred], cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        // 周期中途离开服务状态的失败不告警，调用方随即停下这个周期
        if (outcome.IsFailure && outcome.Error!.Code is not (WorkflowErrors.BookmarkNotFound or WorkflowErrors.LockTimeout) && !LeftService(inCycle))
        {
            LogResumeFailed(_logger, bookmark.Id, outcome.Error.Code);
        }

        return resumed;
    }

    /// <summary>
    /// 在新作用域里以 <paramref name="tenantId"/> 开一次调用执行 <paramref name="handler"/>
    /// </summary>
    private ValueTask<Result> InvokeAsync(string? tenantId, string target, Func<IServiceProvider, ValueTask<Result>> handler, CancellationToken cancellationToken)
        => WorkflowInvocations.InvokeAsync(_services.GetRequiredService<IServiceScopeFactory>(), _services.GetRequiredService<App>(), tenantId, target, handler, cancellationToken);

    /// <summary>
    /// 到了维护周期才清理
    /// </summary>
    private async ValueTask HousekeepIfDueAsync(CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();
        if (now - _lastHousekeeping < _options.HousekeepingInterval)
        {
            return;
        }

        _lastHousekeeping = now;
        await HousekeepAsync(inCycle: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 本节点没有 worker 角色，不起轮询循环
    /// </summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "This node does not have the 'worker' role; due workflow bookmarks are not polled here.")]
    private static partial void LogNotWorker(ILogger logger);

    /// <summary>
    /// 清理失败
    /// </summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Purging ended workflow instances failed with '{ErrorCode}'.")]
    private static partial void LogPollFailed(ILogger logger, string errorCode);

    /// <summary>
    /// 一个分区的扫描失败
    /// </summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Scanning due workflow bookmarks of tenant '{TenantId}' failed with '{ErrorCode}'; other partitions continue.")]
    private static partial void LogPartitionFailed(ILogger logger, string tenantId, string errorCode);

    /// <summary>
    /// 租户目录读取失败
    /// </summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Listing tenants for workflow polling failed with '{ErrorCode}'; only the platform partition is polled this cycle.")]
    private static partial void LogTenantsFailed(ILogger logger, string errorCode);

    /// <summary>
    /// 恢复失败
    /// </summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Resuming due workflow bookmark '{BookmarkId}' failed with '{ErrorCode}'.")]
    private static partial void LogResumeFailed(ILogger logger, string bookmarkId, string errorCode);}
