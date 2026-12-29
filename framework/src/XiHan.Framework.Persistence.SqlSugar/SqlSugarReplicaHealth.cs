// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Hosting;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 从库的健康条目
/// </summary>
/// <remarks>
/// 周期探测的结果加上每个从库的情况：有从库不可读时条目 Degraded，读仍然在别的从库或主库上
/// </remarks>
/// <param name="probe">从库的周期探针，条目的状态取自它</param>
/// <param name="monitor">从库的状态，条目的数据取自它</param>
internal sealed class SqlSugarReplicaHealth(PeriodicHealthContributor probe, SqlSugarReplicaMonitor monitor) : IHealthContributor
{
    /// <inheritdoc />
    public IReadOnlyList<ContributorStatus> Check() => [probe.Check()[0] with { Data = monitor.Data() }];
}
