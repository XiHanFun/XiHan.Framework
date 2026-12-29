// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 建表与分表首写的锁序
/// </summary>
/// <remarks>
/// SQLite 同一个库上：一个连接开着写事务、首次写分表（按需建表，要进 SqlSugar 进程级的建表锁），另一个连接同时经约定建表。
/// 建表先开事务、再进建表锁，与分表首写同序：写入不等建表，建表等写事务提交后照常建完（ADR-0385）。
/// 建表锁是进程级的，并行用例在别的库上建表会让分表首写排队、建表一侧等满忙等超时，所以不与其他用例并行
/// </remarks>
[Collection(nameof(CodeFirstLockGroup))]
public sealed class SqlSugarInitTablesLockOrderTests : IDisposable
{
    /// <summary>
    /// 建表一侧连接的缺省超时（秒）
    /// </summary>
    /// <remarks>
    /// Microsoft.Data.Sqlite 开事务时拿不到写锁按它忙等（连接串的 <c>Default Timeout</c>，不是命令超时）：两边互等时建表等满即失败，测试不必等缺省的 30 秒
    /// </remarks>
    private const int BusyTimeoutSeconds = 5;

    /// <summary>
    /// 两边共用的数据库
    /// </summary>
    private readonly SqliteDatabase _database = new();

    /// <summary>
    /// 建表一侧的连接串
    /// </summary>
    /// <remarks>
    /// 追加了缺省超时，连接池与 <see cref="_database"/> 的分开
    /// </remarks>
    private string CreatorConnectionString => $"{_database.ConnectionString};Default Timeout={BusyTimeoutSeconds}";

    /// <summary>
    /// 先清建表一侧的连接池，再删除临时数据库文件
    /// </summary>
    public void Dispose()
    {
        SqliteDatabase.ClearPool(CreatorConnectionString);
        _database.Dispose();
    }

    [Fact]
    public async Task InitTables_WhileAnotherConnectionWritesItsFirstSplitTable_NeitherWaitsOutTheBusyTimeout()
    {
        using var writer = Client(_database.ConnectionString);
        using var creator = Client(CreatorConnectionString);

        // 写事务先拿到库的写锁，建表随后开始、等这把锁
        writer.Ado.BeginTran();
        writer.Ado.ExecuteCommand("CREATE TABLE IF NOT EXISTS lock_holder (id INTEGER)");
        var creating = Task.Run(() => SqlSugarConventions.InitTables(creator, typeof(TimestampRecord)), TestContext.Current.CancellationToken);
        await Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        Assert.False(creating.IsCompleted, "Table creation finished while another connection held the write lock.");

        // 写事务里首次写分表：要建当月的表，进建表锁。建表一侧要是拿着建表锁等库的写锁，这里就要等到它忙等超时
        var started = Stopwatch.GetTimestamp();
        writer.Insertable(new SplitTableRecord { Id = Guid.CreateVersion7(), RecordedAt = DateTime.UtcNow, Text = "first" }).SplitTable().ExecuteCommand();
        writer.Ado.CommitTran();
        var waited = Stopwatch.GetElapsedTime(started);

        await creating.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.True(waited < TimeSpan.FromSeconds(BusyTimeoutSeconds), $"The split-table write waited {waited} for the table-creation lock.");
        Assert.True(creator.DbMaintenance.IsAnyTable(creator.EntityMaintenance.GetTableName<TimestampRecord>(), isCache: false));
    }

    /// <summary>
    /// 按约定装配的 SQLite 客户端
    /// </summary>
    /// <param name="connectionString">指向 <see cref="_database"/> 的连接串</param>
    private static SqlSugarClient Client(string connectionString) => new(SqlSugarConventions.Apply(new ConnectionConfig { DbType = DbType.Sqlite, ConnectionString = connectionString, IsAutoCloseConnection = true }));
}
