// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.Conformance.Fixtures;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 每个作用域一份连接配置
/// </summary>
/// <remarks>
/// SqlSugar 的分表写入在执行中途把连接配置上的 <c>AopEvents.DataExecuting</c> 置空，建完内层插入再还原；作用域各用自己的那份配置，别的作用域在这段时间里的写入照常经过回调（ADR-0384）
/// </remarks>
public sealed class SqlSugarScopeConfigTests : IDisposable
{
    /// <summary>
    /// 命名连接的名字
    /// </summary>
    private const string Leases = "leases";

    /// <summary>
    /// 写库回调写进订单名称的值
    /// </summary>
    private const string Stamp = "stamped";

    /// <summary>
    /// 分表写入的记录时刻：2026 年 1 月 10 日（UTC）
    /// </summary>
    private static readonly DateTime _january = new(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// 应用默认库
    /// </summary>
    private readonly SqliteDatabase _default = new();

    /// <summary>
    /// 命名连接 <see cref="Leases"/> 的库
    /// </summary>
    private readonly SqliteDatabase _named = new();

    /// <summary>
    /// 删除两个临时数据库文件
    /// </summary>
    public void Dispose()
    {
        _default.Dispose();
        _named.Dispose();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Leases)]
    public async Task SplitTableWrite_InAnotherScope_LeavesTheDataExecutingCallbackInPlace(string? connection)
    {
        await using var host = await StartHostAsync(connection);
        using var gate = new SplitWindowGate();
        var writing = Task.Run(async () =>
        {
            await using var scope = host.Services.CreateAsyncScope();
            var writer = ConnectionOf(scope.ServiceProvider, connection);
            gate.Writer = writer;
            return await writer.Insertable(new GatedSplitRecord { Id = Guid.CreateVersion7(), RecordedAt = _january, Text = "split", Gate = gate }).SplitTable().ExecuteCommandAsync();
        });

        var order = new ConformanceOrder { Id = Guid.CreateVersion7(), Name = "unstamped" };
        try
        {
            Assert.True(gate.Entered.Wait(TimeSpan.FromSeconds(30)), "The split-table write never reached the part where SqlSugar clears the callback.");

            // 分表写入停在回调已空的那段时间里：另一个作用域建一条新增。回调在建的时候逐列调用、改的是实体本身；
            // 分表写入自己开着事务，SQLite 同时只容一个写事务，所以只建不执行
            await using var other = host.Services.CreateAsyncScope();
            _ = ConnectionOf(other.ServiceProvider, connection).Insertable(order);
        }
        finally
        {
            gate.Release();
        }

        Assert.Equal(1, await writing);
        Assert.Equal(Stamp, order.Name);
    }

    /// <summary>
    /// 启动以 SQLite 装配、带写库回调的宿主
    /// </summary>
    /// <remarks>
    /// <paramref name="connection"/> 为 <see langword="null"/> 时两个实体都在默认连接上；否则另声明这个命名连接，两个实体都登记到它
    /// </remarks>
    private Task<TestHost> StartHostAsync(string? connection) => TestHost.StartAsync(
        static builder => builder.UseFeature(new SqlSugarPersistenceFeature(static (binding, config) =>
        {
            config.DbType = DbType.Sqlite;
            config.ConnectionString = binding.ValueOrThrow().Value;
            config.AopEvents = new AopEvents { DataExecuting = StampOrderName };
        })),
        connection is null ? _default.Configuration : [.. _default.Configuration, new($"{SqlSugarPersistenceOptions.ConfigurationSection}:Connections:{connection}", _named.ConnectionString)],
        services =>
        {
            services.AddSingleton(TimeProvider.System);
            if (connection is null)
            {
                services.AddRepository<ConformanceOrder, Guid>();
                services.AddRepository<GatedSplitRecord, Guid>();
            }
            else
            {
                services.AddRepository<ConformanceOrder, Guid>(connection);
                services.AddRepository<GatedSplitRecord, Guid>(connection);
            }
        });

    /// <summary>
    /// 写库回调：新增订单时把名称写成 <see cref="Stamp"/>
    /// </summary>
    private static void StampOrderName(object value, DataFilterModel column)
    {
        if (column.OperationType == DataFilterType.InsertByObject && column.EntityValue is ConformanceOrder && column.PropertyName == nameof(ConformanceOrder.Name))
        {
            column.SetValue(Stamp);
        }
    }

    /// <summary>
    /// 取作用域客户端里的连接
    /// </summary>
    /// <remarks>
    /// <paramref name="connection"/> 为 <see langword="null"/> 时是默认连接，否则是这个命名连接
    /// </remarks>
    private static ISqlSugarClient ConnectionOf(IServiceProvider services, string? connection)
    {
        var client = services.GetRequiredService<ISqlSugarClient>();
        return connection is null ? client : client.AsTenant().GetConnection(connection);
    }
}
