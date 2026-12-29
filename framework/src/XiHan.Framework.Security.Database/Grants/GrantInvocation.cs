// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.Abstractions.UnitOfWork;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions;

namespace XiHan.Framework.Security.Database.Grants;

/// <summary>
/// 单例授予存储读数据库的方式
/// </summary>
/// <remarks>
/// 在根提供者的新作用域里直接开一个只读工作单元，取仓储读完即提交（<see cref="UnitOfWorkScope"/>，ADR-0259）。不经 <c>App.InvokeAsync</c> 再走一遍管道：授予是在 Authorize 阶段被查询的，嵌套调用会再次经过 Tenant / Authorize 阶段（要求租户时没有租户就失败），而且要求应用处于服务状态。授予是平台级数据，实体不实现 <c>IMultiTenant</c>，工作单元不带租户。数据库故障（开启、读取、提交失败，含连接与超时）返回 <see cref="SecurityErrors.StoreUnavailable"/> 并记警告日志；调用方取消照常抛出 <see cref="OperationCanceledException"/>；容器里缺工作单元是装配错误，照常抛出
/// </remarks>
internal sealed partial class GrantInvocation
{
    /// <summary>
    /// 只读、无租户、读主库的工作单元选项
    /// </summary>
    /// <remarks>
    /// 授予决定放不放行：读到落后的从库，撤销就要多等复制延迟，读回来的旧值还要再缓存一轮（ADR-0122）
    /// </remarks>
    private static readonly UnitOfWorkOptions _readOnly = new() { IsReadOnly = true, ReadsPrimary = true };

    /// <summary>
    /// 根服务提供者
    /// </summary>
    /// <remarks>
    /// 每次读取开新作用域
    /// </remarks>
    private readonly IServiceProvider _services;

    /// <summary>
    /// 日志
    /// </summary>
    /// <remarks>
    /// 记录数据库故障的原因：错误本身不带底层异常的文本，不对调用方暴露连接串、主机名一类信息
    /// </remarks>
    private readonly ILogger _logger;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="services">服务提供者</param>
    /// <param name="logger">日志</param>
    public GrantInvocation(IServiceProvider services, ILogger logger)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// 在新作用域的只读工作单元里读仓储并返回结果
    /// </summary>
    /// <remarks>
    /// 数据库故障时返回 <see cref="SecurityErrors.StoreUnavailable"/>
    /// </remarks>
    /// <typeparam name="T">读取结果的类型</typeparam>
    /// <param name="read">用授予仓储读取的方法</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>读取的结果；数据库故障时为存储不可达的错误</returns>
    public async Task<Result<T>> ReadAsync<T>(Func<IRepository<PermissionGrantRecord, Guid>, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(read);
        var result = await UnitOfWorkScope.RunAsync<T>(
            _services,
            _readOnly,
            async (services, ct) => Result.Success(await read(services.GetRequiredService<IRepository<PermissionGrantRecord, Guid>>(), ct).ConfigureAwait(false)),
            Unavailable,
            _logger,
            cancellationToken).ConfigureAwait(false);

        // 读取不返回失败、抛出的已经映射成存储不可达：外壳原样交还的其余失败只有提交返回的那一种
        if (result.IsFailure && !string.Equals(result.Error!.Code, SecurityErrors.StoreUnavailable, StringComparison.Ordinal))
        {
            LogCommitFailed(_logger, result.Error.Code);
            return Unavailable(result.Error);
        }

        return result;
    }

    /// <summary>
    /// 把读取时抛出的异常归为存储不可达
    /// </summary>
    /// <remarks>
    /// 连接、超时（含驱动以取消异常报告的命令超时）、事务失败都算：授予读不到不能当成没有授予，Authorize 阶段据此以 503 结束调用而不是 403。完整异常只进日志；框架自己的异常带错误码，留作内部错误
    /// </remarks>
    /// <param name="exception">异常</param>
    /// <returns>存储不可达的错误</returns>
    private Error Unavailable(Exception exception)
    {
        LogReadFailed(_logger, exception);
        return Unavailable(exception is FrameworkException framework ? framework.ToError() : null);
    }

    /// <summary>
    /// 存储不可达的错误
    /// </summary>
    /// <remarks>
    /// <paramref name="cause"/> 作为内部错误保留，不进响应
    /// </remarks>
    /// <param name="cause">内部错误；没有错误码可留时为 <see langword="null"/></param>
    /// <returns>存储不可达的错误</returns>
    private static Error Unavailable(Error? cause)
        => new(SecurityErrors.StoreUnavailable, SecurityMessages.GrantStoreUnavailable, null, cause);

    /// <summary>
    /// 读授予时数据库抛出异常
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading permission grants from the database failed; the authorization check ends as unavailable.")]
    private static partial void LogReadFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 只读工作单元提交失败
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="code">提交返回的错误码</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Committing the read-only unit of work for permission grants failed with '{Code}'; the authorization check ends as unavailable.")]
    private static partial void LogCommitFailed(ILogger logger, string code);
}
