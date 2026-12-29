// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.EntityFrameworkCore;
using XiHan.Framework.Persistence.EntityFrameworkCore;
using XiHan.Framework.Scheduling.Database.Entities;

namespace XiHan.Framework.Scheduling.Database.Tests;

/// <summary>
/// 登记调度五个实体的 DbContext
/// </summary>
/// <param name="options">上下文选项</param>
public sealed class SchedulingDbContext(DbContextOptions<SchedulingDbContext> options) : DbContext(options)
{
    /// <summary>
    /// 登记五个实体并应用协议约定，与应用的做法一致
    /// </summary>
    /// <param name="modelBuilder">模型构建器</param>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<JobEntity>();
        modelBuilder.Entity<TriggerEntity>();
        modelBuilder.Entity<JobRunEntity>();
        modelBuilder.Entity<SchedulerNodeEntity>();
        modelBuilder.Entity<SchedulerLeaseEntity>();
        modelBuilder.ApplyPersistenceConventions(Database);
    }
}
