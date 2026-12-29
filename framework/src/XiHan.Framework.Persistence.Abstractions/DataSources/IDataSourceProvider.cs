// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.DataSources;

/// <summary>
/// 按定义建运行时数据源的 Provider（持久化 Provider 各登记一个，单例）
/// </summary>
/// <remarks>
/// <see cref="DataSourceRegistry"/> 取第一个 <see cref="Supports"/> 该数据库类型的 Provider。经 <see cref="DataSourceServiceCollectionExtensions.AddDataSourceProvider"/> 登记
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface IDataSourceProvider
{
    /// <summary>
    /// Provider 名（如 <c>sqlsugar</c>），进健康项的数据
    /// </summary>
    string Name { get; }

    /// <summary>
    /// 是否认得该数据库类型（不区分大小写）
    /// </summary>
    /// <param name="databaseType">数据源定义里的数据库类型</param>
    /// <returns>认得并能建实例为真</returns>
    bool Supports(string databaseType);

    /// <summary>
    /// 按定义建数据源
    /// </summary>
    /// <remarks>
    /// 不连库：连不上的库照样建出，使用与探测时报告。失败以结果返回，不抛出（ADR-0150）：数据库类型不认得或连接串格式不合法 → <see cref="PersistenceErrors.DataSourceInvalid"/>（<see cref="DataSourceFailures.Invalid"/>，原因已脱敏）。只有 <paramref name="definition"/> 为 <see langword="null"/> 这类编程错误抛出
    /// </remarks>
    /// <param name="definition">数据源的定义</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>建好的数据源，由调用方释放；失败时为对应的错误</returns>
    ValueTask<Result<IDataSource>> CreateAsync(DataSourceDefinition definition, CancellationToken cancellationToken);

    /// <summary>
    /// 探一次连通性
    /// </summary>
    /// <remarks>
    /// 关系型 Provider 要走一次数据库往返：连接池把空闲连接直接交出来，只打开连接探不出库宕了（ADR-0123）。可用返回成功；连不上返回 <see cref="PersistenceErrors.DataSourceUnavailable"/>（参数 <c>name</c>、<c>reason</c>，原因已脱敏）。取消时抛出 <see cref="OperationCanceledException"/>。健康探测与测试连接都经它
    /// </remarks>
    /// <param name="source">本 Provider 建出的数据源</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>连得上为成功；连不上时为带脱敏原因的错误</returns>
    ValueTask<Result> ProbeAsync(IDataSource source, CancellationToken cancellationToken);
}
