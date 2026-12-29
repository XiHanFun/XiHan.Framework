// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 写入前在独立连接上建出缺少的分表
/// </summary>
/// <remarks>
/// SqlSugar 在写入所在的事务里按需建分表。新周期的第一批写入都发现表不在：一个事务建好表还没提交，别的事务建同一张表就被数据库挡住，等的时候占着 SqlSugar 进程级的建表锁；前一个事务接着写下一张新表时又要等这把锁，互等到命令超时。
/// 这里用 SqlSugar 的两个扩展点先把表建好：<c>StaticConfig.CompleteInsertableFunc</c> 记下这次插入用的连接，<c>StaticConfig.SplitTableCreateTableFunc</c>（<c>SplitTable()</c> 一开始调用）在另一个连接上建表并立即提交。之后 SqlSugar 照旧核对，表已经在，不再在事务里建（ADR-0390）
/// </remarks>
internal static class SplitTableCreation
{
    /// <summary>
    /// 安装扩展点时的锁
    /// </summary>
    private static readonly Lock _installing = new();

    /// <summary>
    /// 还没写入的插入所用的连接，键是插入的实体数组
    /// </summary>
    /// <remarks>
    /// SqlSugar 给建表扩展点的参数里没有连接，给的实体数组与插入构建器上的是同一个实例。弱引用键：没有接着写分表的插入随数组一起回收
    /// </remarks>
    private static readonly ConditionalWeakTable<object, SqlSugarProvider> _owners = [];

    /// <summary>
    /// 各插入构建器类型记下连接的方法，实体不分表时为空
    /// </summary>
    private static readonly ConcurrentDictionary<Type, Action<object>?> _trackers = new();

    /// <summary>
    /// 各库各分表是否已核对存在
    /// </summary>
    /// <remarks>
    /// 键是连接串与表名，值兼作建这张表的锁。核对过的不再核对：表之后被删掉时由 SqlSugar 自己在写入的事务里重建
    /// </remarks>
    private static readonly ConcurrentDictionary<(string ConnectionString, string Table), StrongBox<bool>> _ready = new();

    /// <summary>
    /// 是否已安装
    /// </summary>
    private static bool _installed;

    /// <summary>
    /// 装上 SqlSugar 的两个扩展点，进程内只装一次
    /// </summary>
    /// <remarks>
    /// 应用此前装的照样先执行；应用之后用赋值覆盖掉时，分表回到由 SqlSugar 在事务里建
    /// </remarks>
    public static void Install()
    {
        // 判断与安装在同一把锁内，并发调用也只装一次
        lock (_installing)
        {
            // 已经装过：再装会重复执行
            if (_installed)
            {
                return;
            }

            StaticConfig.CompleteInsertableFunc += Track;
            StaticConfig.SplitTableCreateTableFunc += Create;
            _installed = true;
        }
    }

    /// <summary>
    /// 一行按分表字段的值落在哪张表
    /// </summary>
    /// <remarks>
    /// 与 SqlSugar 的分表写入同一算法，自定义分表规则的由它的规则定
    /// </remarks>
    /// <param name="helper">写入所用连接的分表帮助对象</param>
    /// <param name="entityType">分表实体</param>
    /// <param name="row">要定位的行</param>
    /// <returns>分表的表名</returns>
    public static string TableOf(SplitTableContext helper, Type entityType, object row)
    {
        var split = entityType.GetCustomAttribute<SplitTableAttribute>()!;
        return helper.GetTableName(split.SplitType, helper.GetValue(split.SplitType, row));
    }

    /// <summary>
    /// 记下分表实体的插入所用的连接
    /// </summary>
    /// <param name="insertable">SqlSugar 的插入构建器 <c>InsertableProvider&lt;T&gt;</c></param>
    private static void Track(object insertable) => _trackers.GetOrAdd(insertable.GetType(), static type =>
    {
        var entity = type.GetGenericArguments()[0];
        return entity.IsDefined(typeof(SplitTableAttribute), inherit: true)
            ? typeof(SplitTableCreation).GetMethod(nameof(TrackOwner), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(entity).CreateDelegate<Action<object>>()
            : null;
    })?.Invoke(insertable);

    /// <summary>
    /// 记下一次插入所用的连接
    /// </summary>
    /// <typeparam name="T">分表实体</typeparam>
    /// <param name="insertable">实体类型为 <typeparamref name="T"/> 的插入构建器</param>
    private static void TrackOwner<T>(object insertable)
        where T : class, new()
    {
        var provider = (InsertableProvider<T>)insertable;
        // 有要插入的行才记：之后建表时凭同一个实体数组找回连接
        if (provider.InsertObjs is { Length: > 0 } rows)
        {
            _owners.AddOrUpdate(rows, provider.Context);
        }
    }

    /// <summary>
    /// 建出这批行要写的、还不存在的分表
    /// </summary>
    /// <param name="entityType">分表实体</param>
    /// <param name="rows">要插入的行</param>
    private static void Create(Type entityType, object[] rows)
    {
        // 没记下这批行用的是哪个连接：不插手，由 SqlSugar 自己建表
        if (rows is null || !_owners.TryGetValue(rows, out var owner))
        {
            return;
        }

        // 记录只用一次，取出即删
        _owners.Remove(rows);
        var split = entityType.GetCustomAttribute<SplitTableAttribute>()!;
        // 这个连接或这个实体不归这里管：由 SqlSugar 自己建表
        if (!Applies(owner.CurrentConnectionConfig, split))
        {
            return;
        }

        var helper = owner.SplitHelper(entityType);
        // 按每行的分表字段算出表名，去重后逐张核对
        foreach (var table in rows.Select(row => TableOf(helper, entityType, row)).Distinct())
        {
            var ready = _ready.GetOrAdd((owner.CurrentConnectionConfig.ConnectionString, table), static _ => new StrongBox<bool>());
            // 这张表已核对过：不加锁直接跳过
            if (Volatile.Read(ref ready.Value))
            {
                continue;
            }

            // 同一张表只由一个线程建，其余的等它建完；不同的表、不同的库互不等待
            lock (ready)
            {
                if (!ready.Value)
                {
                    Create(owner, entityType, table);
                    Volatile.Write(ref ready.Value, true);
                }
            }
        }
    }

    /// <summary>
    /// 这个连接上的分表是否由这里建
    /// </summary>
    /// <remarks>
    /// 只管施加过 <see cref="SqlSugarConventions.Apply"/> 的连接。SQLite 一类整库只有一个写者，写事务开着时另一个连接建不了表；其余的库没有验证过连接串认不认 <c>Pooling</c>；应用自己定分表规则的，表名要由它的规则定。这几种仍由 SqlSugar 在写入的事务里建
    /// </remarks>
    /// <param name="config">写入所用连接的配置</param>
    /// <param name="split">实体上的分表特性</param>
    /// <returns>由这里建为真；为假时由 SqlSugar 在写入的事务里建</returns>
    private static bool Applies(ConnectionConfig config, SplitTableAttribute split)
        => config.DbType is DbType.PostgreSQL or DbType.SqlServer or DbType.MySql or DbType.MySqlConnector or DbType.Oracle
            && config.ConfigureExternalServices is { ReflectionInoCacheService: DbTypeScopedReflectionCache, SplitTableService: null }
            && split.CustomSplitTableService is null;

    /// <summary>
    /// 在独立连接上建一张分表
    /// </summary>
    /// <param name="owner">写入所用的连接</param>
    /// <param name="entityType">分表实体</param>
    /// <param name="table">分表的表名</param>
    private static void Create(SqlSugarProvider owner, Type entityType, string table)
    {
        using var client = owner.CopyNew();
        var config = client.CurrentConnectionConfig;
        config.IsAutoCloseConnection = true;
        // 从库可能还没同步到已建好的表，核对与建表都在主库上
        config.SlaveConnectionConfigs = null;
        // 连接不取自连接池：池可能已被等着这张表的事务占满
        config.ConnectionString = $"{config.ConnectionString.TrimEnd(' ', ';')};Pooling=false";
        client.MappingColumns = owner.MappingColumns;
        client.IgnoreColumns = owner.IgnoreColumns;
        // 与 SqlSugar 自己建分表一样不进 SQL 日志
        client.Ado.IsEnableLogEvent = false;
        if (client.DbMaintenance.IsAnyTable(table, isCache: false))
        {
            return;
        }

        client.MappingTables.Add(client.EntityMaintenance.GetEntityInfo(entityType).EntityName, table);
        try
        {
            client.CodeFirst.InitTables(entityType);
        }
        catch when (client.DbMaintenance.IsAnyTable(table, isCache: false))
        {
            // 另一个进程抢先建好了同一张表
        }
    }
}
