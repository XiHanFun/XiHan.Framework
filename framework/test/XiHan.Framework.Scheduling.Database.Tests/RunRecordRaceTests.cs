// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using XiHan.Framework.Persistence.SqlSugar;
using XiHan.Framework.Scheduling.Abstractions.Storage;
using XiHan.Framework.Scheduling.Database.Entities;

namespace XiHan.Framework.Scheduling.Database.Tests;

/// <summary>
/// 运行记录的竞争用例，持久化用 SqlSugar
/// </summary>
public sealed class RunRecordRaceTests : RunRecordRaceSuite
{
    /// <inheritdoc />
    private protected override async Task<(IJobStore Slow, IJobStore Fast, ReadGap Gap)> StartNodesAsync(SqliteDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);
        var gap = new ReadGap(nameof(JobRunEntity));
        var slow = await database.StartHostAsync(services: services => services.AddScoped<ISqlSugarClient>(_ =>
        {
            var client = new SqlSugarClient(SqlSugarConventions.Apply(new ConnectionConfig { DbType = DbType.Sqlite, ConnectionString = database.ConnectionString }));
            client.Aop.OnLogExecuted = (sql, _) => gap.OnExecuted(sql);
            return client;
        }));
        var fast = await database.StartHostAsync();
        return (slow.Services.GetRequiredService<IJobStore>(), fast.Services.GetRequiredService<IJobStore>(), gap);
    }
}
