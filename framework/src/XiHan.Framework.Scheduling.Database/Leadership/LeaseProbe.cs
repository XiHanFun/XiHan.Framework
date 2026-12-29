// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.Abstractions.UnitOfWork;
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Database.Entities;

namespace XiHan.Framework.Scheduling.Database.Leadership;

/// <summary>
/// 健康项 <c>scheduling.database.leader</c> 的探针
/// </summary>
/// <remarks>
/// 租约表可达——读一次本节点竞争的租约行。不经 <c>App.InvokeAsync</c>（启动期应用还不在服务状态会被挡住，探针也不需要 Tenant / Authorize 阶段），而是在根提供者的新作用域里开一个只读工作单元读行（仓储只能在活动的工作单元内使用；<see cref="UnitOfWorkScope"/>，ADR-0259）
/// </remarks>
internal sealed class LeaseProbe
{
    /// <summary>
    /// 只读、无租户的工作单元选项
    /// </summary>
    private static readonly UnitOfWorkOptions _readOnly = new() { IsReadOnly = true };

    /// <summary>
    /// 根服务提供者
    /// </summary>
    /// <remarks>
    /// 每次探测开新作用域
    /// </remarks>
    private readonly IServiceProvider _services;

    /// <summary>
    /// 租约资源名，即租约行的主键
    /// </summary>
    private readonly string _resource;

    /// <summary>
    /// 日志
    /// </summary>
    /// <remarks>
    /// 只记收尾（回滚、释放作用域）的失败；探到的异常由探针宿主记
    /// </remarks>
    private readonly ILogger _logger;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="services">服务提供者</param>
    /// <param name="resource">租约资源名，即租约行的主键</param>
    /// <param name="logger">日志</param>
    public LeaseProbe(IServiceProvider services, string resource, ILogger logger)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _resource = resource ?? throw new ArgumentNullException(nameof(resource));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// 读一次租约行
    /// </summary>
    /// <remarks>
    /// 读到或没读到都算可达，仓储与工作单元抛出的异常原样传播，由探针宿主记成 Degraded
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>读得到就是成功，不管这一行存不存在</returns>
    public ValueTask<Result> ProbeAsync(CancellationToken cancellationToken)
        => UnitOfWorkScope.RunAsync(
            _services,
            _readOnly,
            async (services, ct) =>
            {
                _ = await services.GetRequiredService<IRepository<SchedulerLeaseEntity, string>>().FindAsync(_resource, ct).ConfigureAwait(false);
                return Result.Success();
            },
            _logger,
            cancellationToken);
}
