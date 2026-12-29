// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Data;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;
using DbType = SqlSugar.DbType;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 在每种数据库上都跑一遍的测试基类
/// </summary>
/// <remarks>
/// SQLite 必跑，其余按环境变量跑；MySQL 另跑 <c>NO_BACKSLASH_ESCAPES</c> 模式
/// </remarks>
public abstract class SqlSugarEveryDatabaseTests : IDisposable
{
    /// <summary>
    /// 本测试建出的临时数据库，结束时删除
    /// </summary>
    private readonly List<IDisposable> _databases = [];

    /// <summary>
    /// 要逐个验证的数据库
    /// </summary>
    /// <remarks>
    /// 后一项为真时 MySQL 的会话开 <c>NO_BACKSLASH_ESCAPES</c>
    /// </remarks>
    public static TheoryData<DbType, bool> Databases => new()
    {
        { DbType.Sqlite, false },
        { DbType.PostgreSQL, false },
        { DbType.MySql, false },
        { DbType.MySql, true },
        { DbType.SqlServer, false },
        { DbType.Oracle, false },
    };

    /// <summary>
    /// 删除临时数据库
    /// </summary>
    public void Dispose()
    {
        foreach (var database in _databases)
        {
            database.Dispose();
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// 在一次完整管道调用内执行，失败与异常都抛出
    /// </summary>
    /// <remarks>
    /// 先开事务：MySQL 会话的模式只在开事务时切得过去，不在事务里的异步读取不经过连接回调。管道把没有处理的异常转成统一的结果，测试要看的是原来那个
    /// </remarks>
    /// <param name="host">测试宿主</param>
    /// <param name="action">调用里做的事</param>
    protected static async Task RunAsync(TestHost host, Func<InvocationContext, Task> action)
    {
        ExceptionDispatchInfo? thrown = null;
        var result = await host.InvokeAsync(async context =>
        {
            try
            {
                await context.Services.GetRequiredService<SqlSugarUnitOfWork>().EnsureTransactionAsync(context.CancellationToken);
                await action(context);
            }
            catch (Exception exception)
            {
                thrown = ExceptionDispatchInfo.Capture(exception);
                throw;
            }
        });
        thrown?.Throw();
        result.ThrowIfFailure();
    }

    /// <summary>
    /// 启动宿主，数据库没有配置时跳过
    /// </summary>
    /// <param name="dbType">数据库类型</param>
    /// <param name="noBackslashEscapes">MySQL 的会话是否开 <c>NO_BACKSLASH_ESCAPES</c></param>
    /// <param name="register">登记实体的仓储</param>
    /// <param name="configure">登记 SqlSugar 的回调</param>
    /// <param name="diffLog">哪些实体开差异日志</param>
    /// <returns>已启动的宿主</returns>
    protected Task<TestHost> StartHostAsync(DbType dbType, bool noBackslashEscapes, Action<IServiceCollection> register, Action<AopEvents>? configure = null, Func<Type, bool>? diffLog = null)
    {
        ArgumentNullException.ThrowIfNull(register);
        var configuration = dbType switch
        {
            DbType.PostgreSQL => Keep(PostgresTestServer.CreateDatabase()).Configuration,
            DbType.MySql => Keep(MySqlTestServer.CreateDatabase()).Configuration,
            DbType.SqlServer => Keep(SqlServerTestServer.CreateDatabase()).Configuration,
            DbType.Oracle => Keep(OracleTestServer.CreateSchema()).Configuration,
            _ => Keep(new SqliteDatabase()).Configuration,
        };
        var feature = new SqlSugarPersistenceFeature((binding, config) =>
        {
            config.DbType = dbType;
            config.ConnectionString = binding.ValueOrThrow().Value;
            config.AopEvents = new AopEvents();
            configure?.Invoke(config.AopEvents);
            if (noBackslashEscapes)
            {
                // 驱动不探测服务器的模式，要在连接串里声明；切换会话模式的那条命令不挂在事务上
                config.ConnectionString += ";NoBackslashEscapes=true;IgnoreCommandTransaction=true";
                config.AopEvents.CheckConnectionExecuted = static (connection, _) => DisableBackslashEscapes(connection);
            }
        })
        {
            DiffLog = diffLog,
        };
        return TestHost.StartAsync(
            builder => builder.UseFeature(feature),
            configuration,
            services =>
            {
                services.AddSingleton(TimeProvider.System);
                register(services);
            });
    }

    /// <summary>
    /// 让这个会话的反斜杠不再是转义符
    /// </summary>
    /// <param name="connection">已打开的连接</param>
    private static void DisableBackslashEscapes(IDbConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SET SESSION sql_mode = CONCAT(@@SESSION.sql_mode, ',NO_BACKSLASH_ESCAPES')";
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// 记下临时数据库，测试结束时删除
    /// </summary>
    /// <typeparam name="TDatabase">临时数据库的类型</typeparam>
    /// <param name="database">临时数据库</param>
    /// <returns>传入的同一个数据库</returns>
    protected TDatabase Keep<TDatabase>(TDatabase database)
        where TDatabase : IDisposable
    {
        _databases.Add(database);
        return database;
    }
}
