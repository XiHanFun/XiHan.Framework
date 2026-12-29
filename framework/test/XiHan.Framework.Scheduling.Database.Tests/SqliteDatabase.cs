// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Persistence.EntityFrameworkCore;
using XiHan.Framework.Persistence.SqlSugar;
using XiHan.Framework.Scheduling.Abstractions.Schedulers;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Scheduling.Database.Tests;

/// <summary>
/// 每个测试一个临时 SQLite 文件
/// </summary>
/// <remarks>
/// 宿主装配 SqlSugar 持久化（应用自注册客户端）与数据库调度特性。同一个文件可以启动多个宿主（多节点）。释放时停止全部宿主并删除文件。文件用 WAL 日志且每个连接关掉同步写盘：测试库不需要崩溃安全，省掉每次提交的 fsync 让存储延迟接近内存实现，套件里按内存实现节奏写的等待才不会被磁盘拖慢
/// </remarks>
internal sealed class SqliteDatabase : IAsyncDisposable
{
    /// <summary>
    /// 已启动的宿主
    /// </summary>
    /// <remarks>
    /// 释放时一并停止
    /// </remarks>
    private readonly List<TestHost> _hosts = [];

    /// <summary>
    /// 文件是否已切到 WAL 日志（该设置持久在文件里，只需做一次）
    /// </summary>
    private bool _journaled;

    /// <summary>
    /// 数据库文件的完整路径
    /// </summary>
    /// <remarks>
    /// 位于系统临时目录，文件名带随机后缀以免测试之间互相干扰
    /// </remarks>
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"xihan-scheduling-{Guid.NewGuid():N}.db");

    /// <summary>
    /// 指向该文件的 SQLite 连接串
    /// </summary>
    public string ConnectionString => $"Data Source={Path}";

    /// <summary>
    /// 宿主配置
    /// </summary>
    /// <remarks>
    /// 开启 <c>InitTables</c> 建表、轮询周期 1 小时（引擎不自行动作，由用例按需覆盖）
    /// </remarks>
    public static IEnumerable<KeyValuePair<string, string?>> Configuration =>
    [
        new("XiHan:Persistence:SqlSugar:InitTables", "true"),
        new($"{SchedulerOptions.ConfigurationSection}:PollIntervalSeconds", "3600"),
    ];

    /// <summary>
    /// 启动装配了本数据库与 <see cref="DatabaseSchedulingFeature"/> 的宿主
    /// </summary>
    /// <remarks>
    /// 后给的配置覆盖默认配置；<paramref name="configure"/> 在两个特性之后再装配别的特性（如依赖调度的探针）
    /// </remarks>
    public async Task<TestHost> StartHostAsync(IEnumerable<KeyValuePair<string, string?>>? configuration = null, Action<IServiceCollection>? services = null, Action<AppBuilder>? configure = null)
    {
        EnsureWriteAheadLog();
        // 内存配置不接受重复键：后给的覆盖默认的
        var settings = Configuration.ToDictionary(static pair => pair.Key, static pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        foreach (var pair in configuration ?? [])
        {
            settings[pair.Key] = pair.Value;
        }

        var host = await TestHost.StartAsync(
            b =>
            {
                b.UseFeature(new SqlSugarPersistenceFeature()).UseFeature<DatabaseSchedulingFeature>();
                configure?.Invoke(b);
            },
            settings,
            collection =>
            {
                collection.AddScoped<ISqlSugarClient>(_ => CreateClient());
                services?.Invoke(collection);
            });
        _hosts.Add(host);
        return host;
    }

    /// <summary>
    /// 启动持久化用 EF Core 的宿主
    /// </summary>
    /// <remarks>
    /// 同一个文件只能用一种持久化：两者的时间列存法不同
    /// </remarks>
    /// <param name="interceptor">挂到上下文上的拦截器；为 <see langword="null"/> 时不挂</param>
    /// <returns>已启动的宿主，随本对象一起释放</returns>
    public async Task<TestHost> StartEntityFrameworkCoreHostAsync(IInterceptor? interceptor = null)
    {
        EnsureWriteAheadLog();
        var host = await TestHost.StartAsync(
            builder => builder
                .UseFeature(new EntityFrameworkCorePersistenceFeature<SchedulingDbContext>((_, options) =>
                {
                    options.UseSqlite(ConnectionString);
                    if (interceptor is not null)
                    {
                        options.AddInterceptors(interceptor);
                    }
                }))
                .UseFeature<DatabaseSchedulingFeature>(),
            [
                new("XiHan:Persistence:EntityFrameworkCore:EnsureCreated", "true"),
                new($"{SchedulerOptions.ConfigurationSection}:PollIntervalSeconds", "3600"),
            ]);
        _hosts.Add(host);
        return host;
    }

    /// <summary>
    /// 停止全部宿主，清空本库的连接池并删除数据库文件及其日志、WAL 与共享内存文件
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            await host.DisposeAsync();
        }

        _hosts.Clear();
        // SQLite 连接会被池化并持有文件句柄，先清空本库的连接池，Windows 上才能删除文件；
        // 引擎停止后运行结束的收尾回调（推算间隔触发器的下一次）可能还在用连接，文件仍被占用时等它结束再删
        // 只清本库连接串的连接池（连接池按连接串分组）。不用 SqliteConnection.ClearAllPools()：它清整个进程的连接池，会把并行用例此刻正在打开的连接当作泄漏回收并关掉句柄，那个用例随即以 ObjectDisposedException（SQLitePCL.sqlite3）失败
        // SqlSugar 在 SQLite 上读数据后不释放命令（AdoProvider.GetDataReader 只对别的数据库 Dispose），事务里用过的命令被回收后，
        // 连接关闭时已够不着它，它的预编译语句要等终结器才 finalize；在此之前 sqlite3_close_v2 把库留成僵尸、文件一直占着
        // 先回收并等终结器跑完，库才真正关掉
        GC.Collect();
        GC.WaitForPendingFinalizers();
        using var connection = new SqliteConnection(ConnectionString);
        for (var attempt = 0; ; attempt++)
        {
            SqliteConnection.ClearPool(connection);
            try
            {
                File.Delete(Path);
                break;
            }
            catch (IOException) when (attempt < 50)
            {
                await Task.Delay(100);
            }
        }

        File.Delete(Path + "-journal");
        File.Delete(Path + "-wal");
        File.Delete(Path + "-shm");
    }

    /// <summary>
    /// 创建一个作用域的客户端：按协议约定配置映射，连接建好后关掉同步写盘
    /// </summary>
    private SqlSugarClient CreateClient()
    {
        var client = new SqlSugarClient(SqlSugarConventions.Apply(new ConnectionConfig { DbType = DbType.Sqlite, ConnectionString = ConnectionString }));
        client.Ado.ExecuteCommand("PRAGMA synchronous=OFF");
        return client;
    }

    /// <summary>
    /// 第一次启动宿主前把文件切到 WAL 日志：提交只追加日志，读不阻塞写
    /// </summary>
    private void EnsureWriteAheadLog()
    {
        if (_journaled)
        {
            return;
        }

        using var connection = new SqliteConnection(ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL";
        command.ExecuteNonQuery();
        _journaled = true;
    }
}
