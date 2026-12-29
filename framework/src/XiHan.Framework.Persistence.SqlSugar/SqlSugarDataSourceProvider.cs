// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Data.Common;
using SqlSugar;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Persistence.Abstractions.DataSources;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 按定义建 <see cref="SqlSugarDataSource"/> 的 Provider
/// </summary>
/// <remarks>
/// 数据库类型是 SqlSugar <see cref="DbType"/> 枚举的名字（不区分大小写；<see cref="DbType.Custom"/> 与数字不认）。建实例时由驱动解析连接串（只构造连接对象，不打开），格式错即以 <see cref="ArgumentException"/> 拒绝；探测打开原生 <see cref="DbConnection"/> 再关闭，驱动的异常消息脱敏后作为原因
/// </remarks>
internal sealed class SqlSugarDataSourceProvider : IDataSourceProvider
{
    /// <summary>
    /// Provider 名
    /// </summary>
    public const string ProviderName = "sqlsugar";

    /// <inheritdoc />
    public string Name => ProviderName;

    /// <inheritdoc />
    public bool Supports(string databaseType) => TryParse(databaseType, out _);

    /// <inheritdoc />
    public ValueTask<Result<IDataSource>> CreateAsync(DataSourceDefinition definition, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        cancellationToken.ThrowIfCancellationRequested();
        // 不是 SqlSugar 认得的数据库类型名：定义不合法
        if (!TryParse(definition.DatabaseType, out var databaseType))
        {
            return ValueTask.FromResult(Result.Failure<IDataSource>(DataSourceFailures.Invalid(definition, $"Database type '{definition.DatabaseType}' is not a SqlSugar DbType name.")));
        }

        // 登记时就让驱动解析连接串：格式错在这里拒绝，不等第一次使用；取 Ado.Connection 只构造连接对象、不打开
        // SqlSugar 把驱动的解析异常包成自己的异常，原因取消息链并脱敏
        try
        {
            using var client = new SqlSugarClient(CreateConfig(definition, databaseType));
            _ = client.Ado.Connection;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 驱动解析不了连接串：同样按定义不合法返回，原因先脱敏
            return ValueTask.FromResult(Result.Failure<IDataSource>(DataSourceFailures.Invalid(definition, ConnectionStrings.Describe(exception, definition.ConnectionString))));
        }

        return ValueTask.FromResult(Result.Success<IDataSource>(new SqlSugarDataSource(definition, databaseType)));
    }

    /// <inheritdoc />
    public async ValueTask<Result> ProbeAsync(IDataSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        var sugar = source as SqlSugarDataSource ?? throw new ArgumentException($"Data source '{source.Name}' was not created by the SqlSugar provider.", nameof(source));
        try
        {
            // 另建客户端探测：不碰共享客户端所在调用链上的事务。走一次往返：连接池里有空闲连接时只打开连接探不出库宕了（ADR-0123）
            await SqlSugarRoundTrip.RunAsync(CreateConfig(sugar.Definition, sugar.SugarType), cancellationToken).ConfigureAwait(false);
            return Result.Success();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 连不上或查询失败：作为结果返回，原因先脱敏；取消照常抛出
            return Error.Unavailable(PersistenceErrors.DataSourceUnavailable, PersistenceMessages.DataSourceUnavailable, MessageArguments.Of(("name", sugar.Name), ("reason", ConnectionStrings.Describe(exception, sugar.Definition.ConnectionString))));
        }
    }

    /// <summary>
    /// 按定义建连接配置（每次一份新的）
    /// </summary>
    /// <remarks>
    /// <c>ConfigId</c> 是数据源名；每次操作自动开关连接；不施加实体约定；PostgreSQL 不自动转小写、Oracle 不自动转大写——外部库里的标识符可能是加了引号的大小写混合名，改了大小写就查不到
    /// </remarks>
    /// <param name="definition">数据源的定义</param>
    /// <param name="databaseType">已解析出的数据库类型</param>
    /// <returns>新的连接配置</returns>
    internal static ConnectionConfig CreateConfig(DataSourceDefinition definition, DbType databaseType) => new()
    {
        ConfigId = definition.Name,
        DbType = databaseType,
        ConnectionString = definition.ConnectionString,
        IsAutoCloseConnection = true,
        MoreSettings = new ConnMoreSettings { PgSqlIsAutoToLower = false, PgSqlIsAutoToLowerCodeFirst = false, IsAutoToUpper = false },
    };

    /// <summary>
    /// 把数据库类型名解析为 <see cref="DbType"/>
    /// </summary>
    /// <remarks>
    /// 只认枚举名（字母，不区分大小写），不认数字与 <see cref="DbType.Custom"/>（它要应用另外提供驱动程序集）
    /// </remarks>
    /// <param name="databaseType">定义里写的数据库类型名</param>
    /// <param name="value">解析出的类型；返回假时没有意义</param>
    /// <returns>是可用的类型名为真</returns>
    internal static bool TryParse(string? databaseType, out DbType value)
    {
        value = default;
        return !string.IsNullOrWhiteSpace(databaseType)
            && databaseType.All(char.IsAsciiLetter)
            && Enum.TryParse(databaseType, ignoreCase: true, out value)
            && Enum.IsDefined(value)
            && value != DbType.Custom;
    }
}
