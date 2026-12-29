// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 仓储写入多行时，文本与时间按参数传给数据库
/// </summary>
/// <remarks>
/// SqlSugar 的多行新增与按列表更新（一行的列表也算，分表更新一律如此）把文本拼成只转义单引号的字面量，有几种文本会被悄悄改掉：同时有单引号、右括号与 <c>\'</c> 的，反斜杠全部加倍；Oracle 上含 <c>@列名</c>、<c>:type</c> 这类字样的（如邮箱、时间）被当成参数名改写；Oracle 新增时含 <c>{SugarSeq:=}</c> 的不加引号就成了语句的一部分。
/// 这里用 SqlSugar 的两个扩展点（<c>StaticConfig.CompleteInsertableFunc</c>、<c>CompleteUpdateableFunc</c>）给文本列换上写成参数的转换器，仓储按 <see cref="CommandBatches"/> 分段，参数不会超过数据库的上限。<see cref="DateTime"/> 列也这样换：拼成的字面量在 SQLite、MySQL、SQL Server 上只到毫秒，早于 1900 年的还会改成 1900-01-01；在主键里时，更新按它找不到带微秒的行，还不报错。只管仓储自己发起的写入：应用直接用客户端时行数不分段，换成参数会超限；对列表再用 <c>IgnoreColumns(true)</c>、<c>WhereColumns(…)</c> 的，SqlSugar 按列名找参数，换了名字就找不到（ADR-0100）
/// </remarks>
internal static class TextParameters
{
    /// <summary>
    /// SqlSugar 在 Oracle 上长于这个长度的文本自己就按参数传
    /// </summary>
    private const int OracleLiteralLength = 1000;

    /// <summary>
    /// SqlSugar 用来嵌入 Oracle 序列的标记
    /// </summary>
    /// <remarks>
    /// 新增的文本里只要有它，SqlSugar 就去掉标记、把剩下的原样放进语句
    /// </remarks>
    private const string OracleSequenceMark = "{SugarSeq:=}";

    /// <summary>
    /// 连接配置没有给最小日期时，SqlSugar 用的那一个
    /// </summary>
    private static readonly DateTime _defaultMinDate = new(1900, 1, 1);

    /// <summary>
    /// 安装扩展点时的锁
    /// </summary>
    private static readonly Lock _installing = new();

    /// <summary>
    /// 当前调用里仓储正在写的实体或实体列表
    /// </summary>
    private static readonly AsyncLocal<object?> _writing = new();

    /// <summary>
    /// 各写入构建器类型换转换器的方法
    /// </summary>
    private static readonly ConcurrentDictionary<Type, Action<object>> _markers = new();

    /// <summary>
    /// 是否已安装
    /// </summary>
    private static bool _installed;

    /// <summary>
    /// 装上 SqlSugar 的两个扩展点，进程内只装一次
    /// </summary>
    /// <remarks>
    /// 应用此前装的照样先执行；应用之后用赋值覆盖掉时，文本回到由 SqlSugar 拼成字面量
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

            StaticConfig.CompleteInsertableFunc += static insertable => Mark(insertable, nameof(MarkInsert));
            StaticConfig.CompleteUpdateableFunc += static updateable => Mark(updateable, nameof(MarkUpdate));
            _installed = true;
        }
    }

    /// <summary>
    /// 执行仓储的一次写入，其中的文本按参数传
    /// </summary>
    /// <remarks>
    /// 异步方法里设的值不会带回调用方，写入结束后自然还原
    /// </remarks>
    /// <param name="entityOrList">要写的单个实体或实体列表，与交给 SqlSugar 的是同一批实例</param>
    /// <param name="write">交给 SqlSugar 执行的写入</param>
    /// <returns>影响的行数</returns>
    public static async Task<int> WriteAsync(object entityOrList, Func<Task<int>> write)
    {
        _writing.Value = entityOrList;
        return await write().ConfigureAwait(false);
    }

    /// <summary>
    /// 给刚建出的写入构建器换上转换器
    /// </summary>
    /// <param name="builder">SqlSugar 的写入构建器</param>
    /// <param name="marker">对应的处理方法名</param>
    private static void Mark(object builder, string marker)
    {
        // 不在仓储的写入里：是应用直接用客户端，不插手
        if (_writing.Value is null)
        {
            return;
        }

        _markers.GetOrAdd(
            builder.GetType(),
            static (type, method) => typeof(TextParameters).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(type.GetGenericArguments()[0]).CreateDelegate<Action<object>>(),
            marker)(builder);
    }

    /// <summary>
    /// 处理一次新增
    /// </summary>
    /// <typeparam name="T">实体类型</typeparam>
    /// <param name="builder">实体类型为 <typeparamref name="T"/> 的新增构建器</param>
    private static void MarkInsert<T>(object builder)
        where T : class, new()
    {
        var provider = (InsertableProvider<T>)builder;
        // 只有一行时 SqlSugar 本来就逐列按参数传
        if (provider.InsertObjs is { Length: > 1 } rows && IsWriting(rows[0]))
        {
            Convert(provider.InsertBuilder.DbColumnInfoList, provider.EntityInfo, provider.Context.CurrentConnectionConfig, inserting: true);
        }
    }

    /// <summary>
    /// 处理一次更新
    /// </summary>
    /// <typeparam name="T">实体类型</typeparam>
    /// <param name="builder">实体类型为 <typeparamref name="T"/> 的更新构建器</param>
    private static void MarkUpdate<T>(object builder)
        where T : class, new()
    {
        var provider = (UpdateableProvider<T>)builder;
        // 一行也要换：SqlSugar 对只有一行的列表同样拼字面量
        if (provider.UpdateObjs is { Length: > 0 } rows && IsWriting(rows[0]))
        {
            Convert(provider.UpdateBuilder.DbColumnInfoList, provider.EntityInfo, provider.Context.CurrentConnectionConfig, inserting: false);
        }
    }

    /// <summary>
    /// 这一行是不是仓储正在写的
    /// </summary>
    /// <remarks>
    /// 写入过程里还会执行应用的回调（SQL 日志、差异日志），它们用同一个客户端写别的行，不能当成仓储的写入。分表写入由 SqlSugar 按表拆成几组，每组仍是这一批里的实例
    /// </remarks>
    /// <param name="row">构建器上的第一行</param>
    /// <returns>属于这次写入时为 <see langword="true"/></returns>
    private static bool IsWriting(object row)
    {
        // 单个实体：就是它自己
        if (_writing.Value is not IList rows)
        {
            return ReferenceEquals(_writing.Value, row);
        }

        foreach (var written in rows)
        {
            if (ReferenceEquals(written, row))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 逐列换上转换器
    /// </summary>
    /// <param name="columns">各行各列的值</param>
    /// <param name="entity">实体的映射</param>
    /// <param name="config">写入所用连接的配置</param>
    /// <param name="inserting">是否新增</param>
    private static void Convert(List<DbColumnInfo> columns, EntityInfo entity, ConnectionConfig config, bool inserting)
    {
        // 新增的列上没有标出主键，按实体的映射认
        var keyTimes = entity.Columns.FindAll(static column => column.IsPrimarykey && column.UnderType == typeof(DateTime)).ConvertAll(static column => column.PropertyName);
        foreach (var column in columns)
        {
            var keyTime = keyTimes.Contains(column.PropertyName);
            if (ConverterOf(column, keyTime, config, inserting) is not { } converter)
            {
                continue;
            }

            column.SqlParameterDbType = converter;
            // 没有赋过值的时间照旧写成最小日期，与拼字面量时一样。主键不改：它要与库里的值相同才找得到行
            if (!keyTime && column.Value is DateTime time && time == DateTime.MinValue)
            {
                column.Value = config.MoreSettings?.DbMinDate ?? _defaultMinDate;
            }
        }
    }

    /// <summary>
    /// 一列的值要换上的转换器
    /// </summary>
    /// <remarks>
    /// 只管核对过的几种数据库
    /// </remarks>
    /// <param name="column">一行里的一列</param>
    /// <param name="keyTime">是不是主键里的 <see cref="DateTime"/> 列</param>
    /// <param name="config">写入所用连接的配置</param>
    /// <param name="inserting">是否新增</param>
    /// <returns>转换器类型，不用换时为空</returns>
    private static Type? ConverterOf(DbColumnInfo column, bool keyTime, ConnectionConfig config, bool inserting)
    {
        // 已有自己的转换器、按数组写的：不动
        if (column.SqlParameterDbType is Type || column.IsArray)
        {
            return null;
        }

        // 值由语句算出（服务器时间、[SugarColumn] 上写的 SQL）：SqlSugar 不用转换器
        if (inserting ? column.InsertServerTime || !string.IsNullOrEmpty(column.InsertSql) : column.UpdateServerTime || !string.IsNullOrEmpty(column.UpdateSql))
        {
            return null;
        }

        return column.Value switch
        {
            string text => TextConverterOf(column, text, config.DbType, inserting),
            // 主键要与库里的值分毫不差，一律换
            DateTime when keyTime => TimeConverterOf(config.DbType),
            // PostgreSQL 上主键以外的时间本来就按参数传；DisableMillisecond 只对字面量起作用，应用开了它就不换
            DateTime when config.DbType != DbType.PostgreSQL && config.MoreSettings?.DisableMillisecond != true => TimeConverterOf(config.DbType),
            _ => null,
        };
    }

    /// <summary>
    /// 时间要换上的转换器
    /// </summary>
    /// <param name="dbType">写入所用连接的数据库类型</param>
    /// <returns>转换器类型，没有核对过的数据库为空</returns>
    private static Type? TimeConverterOf(DbType dbType) => dbType switch
    {
        DbType.Sqlite or DbType.PostgreSQL or DbType.MySql or DbType.Oracle => typeof(TimeParameterConverter),
        DbType.SqlServer => typeof(SqlServerTimeParameterConverter),
        _ => null,
    };

    /// <summary>
    /// 一列文本要换上的转换器
    /// </summary>
    /// <remarks>
    /// MySQL 不在内：SqlSugar 在它上面本来就把文本按参数传
    /// </remarks>
    /// <param name="column">一行里的一列</param>
    /// <param name="text">这一列的文本</param>
    /// <param name="dbType">写入所用连接的数据库类型</param>
    /// <param name="inserting">是否新增</param>
    /// <returns>转换器类型，不用换时为空</returns>
    private static Type? TextConverterOf(DbColumnInfo column, string text, DbType dbType, bool inserting)
    {
        return dbType switch
        {
            DbType.Sqlite => typeof(TextParameterConverter),
            // 声明为非 Unicode 的列照样按非 Unicode 传，与字面量不带 N 前缀一致
            DbType.SqlServer => column.SqlParameterDbType is System.Data.DbType.AnsiString or System.Data.DbType.AnsiStringFixedLength ? typeof(AnsiTextParameterConverter) : typeof(TextParameterConverter),
            // 更新时 JSON 列本来就按参数传，而且要标成 JSON 类型
            DbType.PostgreSQL => column.IsJson && !inserting ? null : typeof(PostgreSqlTextParameterConverter),
            DbType.Oracle => OracleConverterOf(column, text, inserting),
            _ => null,
        };
    }

    /// <summary>
    /// Oracle 上一列文本要换上的转换器
    /// </summary>
    /// <param name="column">一行里的一列</param>
    /// <param name="text">这一列的文本</param>
    /// <param name="inserting">是否新增</param>
    /// <returns>转换器类型，SqlSugar 本来就按参数传时为空</returns>
    private static Type? OracleConverterOf(DbColumnInfo column, string text, bool inserting)
    {
        // 新增时 nvarchar2 列本来就按参数传，不看文本的内容
        if (inserting && column.DataType == "nvarchar2")
        {
            return null;
        }

        // 长文本 SqlSugar 自己按参数传，再换一次就传两份；新增时带序列标记的例外，多长都会拼进语句
        if (text.Length > OracleLiteralLength && !(inserting && text.Contains(OracleSequenceMark, StringComparison.Ordinal)))
        {
            return null;
        }

        return IsNational(column.DataType) ? typeof(OracleNationalTextParameterConverter) : typeof(OracleTextParameterConverter);
    }

    /// <summary>
    /// 是不是 Oracle 的国家字符集列
    /// </summary>
    /// <param name="dataType">列类型</param>
    /// <returns>是 <c>nvarchar2</c>、<c>nchar</c> 或 <c>nclob</c> 时为 <see langword="true"/></returns>
    private static bool IsNational(string? dataType)
        => dataType is not null
            && (dataType.StartsWith("nvarchar", StringComparison.OrdinalIgnoreCase) || dataType.StartsWith("nchar", StringComparison.OrdinalIgnoreCase) || dataType.StartsWith("nclob", StringComparison.OrdinalIgnoreCase));
}
