// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Scheduling.Abstractions.Storage;
using XiHan.Framework.Scheduling.Database.Entities;

namespace XiHan.Framework.Scheduling.Database.Tests;

/// <summary>
/// 运行记录的竞争用例，持久化用 EF Core
/// </summary>
/// <remarks>
/// 可空的并发令牌在旧行上比对的是空值；冲突之后的重读要拿到对方写入的行，不能是跟踪器里的旧值
/// </remarks>
public sealed class EntityFrameworkCoreRunRecordRaceTests : RunRecordRaceSuite
{
    /// <inheritdoc />
    private protected override async Task<(IJobStore Slow, IJobStore Fast, ReadGap Gap)> StartNodesAsync(SqliteDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);
        var gap = new ReadGap(nameof(JobRunEntity));
        var slow = await database.StartEntityFrameworkCoreHostAsync(new ReadGapInterceptor(gap));
        var fast = await database.StartEntityFrameworkCoreHostAsync();
        return (slow.Services.GetRequiredService<IJobStore>(), fast.Services.GetRequiredService<IJobStore>(), gap);
    }
}
