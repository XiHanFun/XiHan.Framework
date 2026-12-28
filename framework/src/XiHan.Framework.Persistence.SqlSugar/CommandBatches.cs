// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 仓储一条命令能带的行数
/// </summary>
/// <remarks>
/// SqlSugar 把一次多行写入拼成一条命令：转换器列（约定的 <see cref="DateTimeOffset"/> 列等）与文本列、主键里的时间列（<see cref="TextParameters"/>）每行生成一个参数，数字、Guid 等其余值内联成字面量；按主键 <c>IN</c> 取行与删除时，文本主键一个值一个参数，其余主键内联成字面量列表，几列主键的删除逐行 <c>OR</c> 起来、一列一个参数；带差异日志的更新按主键逐行 <c>OR</c> 起来查写前值与写后值。行数一多就撞上数据库的限制：SQL Server 一次请求最多 2100 个参数（同一命令里的多条语句共用），Oracle 19c 及以前的 <c>IN</c> 列表最多 1000 项（ORA-01795），SQLite 的表达式深度最多 1000。仓储把批量写入与按主键取行按这里的行数分段，每段一条命令依次执行，都在工作单元的同一事务里。SqlSugar 自带的分页写入（<c>PageSize(n)</c>）不用：分表入口不认它、按对象删除没有它，开了差异日志时每页的业务数据被换成 SqlSugar 自己的模型，行数也要调用方按参数上限去算
/// </remarks>
internal static class CommandBatches
{
    /// <summary>
    /// 一条命令最多带的行数（或主键个数）
    /// </summary>
    /// <remarks>
    /// 低于 Oracle <c>IN</c> 列表与 SQLite 表达式深度的上限（都是 1000），留出余量
    /// </remarks>
    public const int MaxRows = 500;

    /// <summary>
    /// 一条写入命令最多带几行
    /// </summary>
    /// <remarks>
    /// 每行最多每列一个参数（文本列、转换器列、<c>TimeOnly</c> / <c>DateOnly</c> 列等生成参数，按列数算更保守），参数预算除以列数，不超过 <see cref="MaxRows"/>，至少一行
    /// </remarks>
    /// <param name="dbType">命令所在连接的数据库类型</param>
    /// <param name="columns">实体映射的列数</param>
    /// <returns>行数，从 1 到 <c>MaxRows</c></returns>
    public static int RowsPerWrite(DbType dbType, int columns)
        => Math.Clamp(ParameterBudget(dbType) / Math.Max(columns, 1), 1, MaxRows);

    /// <summary>
    /// 一条命令可用的参数个数
    /// </summary>
    /// <remarks>
    /// 各库的上限减去余量：SQL Server 一次请求 2100；PostgreSQL（Npgsql）、MySQL（服务器端预处理语句）与 Oracle 一条语句 65535；SqlSugar 在这几种库上把多行写入拆成几条语句，按整条命令算更保守。SQLite 一条语句可以有 32766 个，但驱动执行每条语句都把命令的全部参数按名字找一遍，参数越多每行越慢；它在进程内执行，多发几条命令没有网络开销，所以取得小。其他数据库类型没有核对过，按最严的 SQL Server 算
    /// </remarks>
    /// <param name="dbType">命令所在连接的数据库类型</param>
    /// <returns>一条命令最多带的参数个数，已留余量</returns>
    public static int ParameterBudget(DbType dbType) => dbType switch
    {
        DbType.PostgreSQL or DbType.MySql or DbType.Oracle => 60_000,
        DbType.Sqlite => 500,
        _ => 2_000,
    };

    /// <summary>
    /// 把列表按顺序切成每段不超过 <paramref name="size"/> 项的列表
    /// </summary>
    /// <remarks>
    /// 不超过时原样返回这一个列表；分段是 <see cref="List{T}"/>，SqlSugar 的按对象入口与差异日志入口据此识别为多行
    /// </remarks>
    /// <typeparam name="T">项的类型</typeparam>
    /// <param name="items">要切分的列表</param>
    /// <param name="size">每段最多几项，至少为 1</param>
    /// <returns>按原顺序切出的各段；空列表给出一个空段</returns>
    public static IEnumerable<List<T>> Split<T>(List<T> items, int size)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        // 一段就装得下：原样交回，不复制
        if (items.Count <= size)
        {
            yield return items;
            yield break;
        }

        for (var offset = 0; offset < items.Count; offset += size)
        {
            yield return items.GetRange(offset, Math.Min(size, items.Count - offset));
        }
    }
}
