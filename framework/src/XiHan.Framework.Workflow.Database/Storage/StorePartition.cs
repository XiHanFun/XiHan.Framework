// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Persistence.Abstractions.UnitOfWork;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions;

namespace XiHan.Framework.Workflow.Database.Storage;

/// <summary>
/// 存储共用的分区核对与错误归类
/// </summary>
/// <remarks>
/// 存储在调用方的工作单元里读写：分区（存储方法的 <c>tenantId</c>）必须等于工作单元的租户——租户分区的行实现 <c>IMultiTenant</c>，持久化按工作单元的租户写入、过滤并选择分片连接，两者不一致时数据会落进别的分区，那是编程错误，抛出而不是改写
/// </remarks>
internal static class StorePartition
{
    /// <summary>
    /// 分区必须等于调用方工作单元的租户
    /// </summary>
    /// <param name="unitOfWork">调用方的工作单元</param>
    /// <param name="tenantId">要访问的分区的租户 ID；平台为 <see langword="null"/></param>
    public static void Ensure(IUnitOfWork unitOfWork, string? tenantId)
    {
        ArgumentNullException.ThrowIfNull(unitOfWork);
        // 两者不一致是编程错误：会读写到别的租户的库，直接抛出
        if (!string.Equals(unitOfWork.Options.TenantId, tenantId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"The workflow store was asked for the partition of tenant '{tenantId}' but the unit of work belongs to tenant '{unitOfWork.Options.TenantId}'.");
        }
    }

    /// <summary>
    /// 写入的记录属于的租户必须等于写入的分区
    /// </summary>
    /// <param name="tenantId">写入的分区的租户 ID；平台为 <see langword="null"/></param>
    /// <param name="ownerTenantId">记录自己带的租户 ID；平台为 <see langword="null"/></param>
    /// <param name="kind">记录的种类，写进异常消息</param>
    /// <param name="id">记录的 ID，写进异常消息</param>
    public static void EnsureOwned(string? tenantId, string? ownerTenantId, string kind, string id)
    {
        // 记录属于别的租户：不写进这个分区，直接抛出
        if (!string.Equals(tenantId, ownerTenantId, StringComparison.Ordinal))
        {
            throw new ArgumentException($"The {kind} '{id}' belongs to tenant '{ownerTenantId}' but was written into the partition of tenant '{tenantId}'.", nameof(ownerTenantId));
        }
    }

    /// <summary>
    /// 失败归为存储不可达，成功原样返回
    /// </summary>
    /// <remarks>
    /// 只读工作单元的拒绝（<see cref="PersistenceErrors.ReadOnly"/>）原样返回：它是只读操作写了数据的代码缺陷（HTTP 500），不是存储不可达
    /// </remarks>
    /// <typeparam name="T">值的类型</typeparam>
    /// <param name="result">存储操作的结果</param>
    /// <returns>成功原样返回，失败归为存储不可达</returns>
    public static Result<T> OrUnavailable<T>(Result<T> result) => result.IsSuccess ? result : Unavailable(result.Error!);

    /// <summary>
    /// 失败归为存储不可达，成功原样返回
    /// </summary>
    /// <param name="result">存储操作的结果</param>
    /// <returns>成功原样返回，失败归为存储不可达</returns>
    public static Result OrUnavailable(Result result) => result.IsSuccess ? result : Unavailable(result.Error!);

    /// <summary>
    /// 把失败归为存储不可达
    /// </summary>
    /// <remarks>
    /// 已经是 <see cref="WorkflowErrors.StoreUnavailable"/> 或只读拒绝的原样返回，否则以原错误码为原因、原错误为内部错误包一层
    /// </remarks>
    /// <param name="cause">原错误</param>
    /// <returns>存储不可达的错误，或原样的只读拒绝</returns>
    public static Error Unavailable(Error cause)
    {
        ArgumentNullException.ThrowIfNull(cause);
        return cause.Code is WorkflowErrors.StoreUnavailable or PersistenceErrors.ReadOnly
            ? cause
            : new Error(WorkflowErrors.StoreUnavailable, WorkflowMessages.StoreUnavailable, MessageArguments.Of(("reason", cause.Code)), cause);
    }

    /// <summary>
    /// 把抛出的异常归为存储不可达
    /// </summary>
    /// <remarks>
    /// 框架自己的异常带错误码：以它为原因、它转成的错误为内部错误。其余异常的消息是驱动写的，可能带连接串与主机名：原因只写类型全名，完整异常由调用方记进日志（ADR-0259）
    /// </remarks>
    /// <param name="exception">异常</param>
    /// <returns>存储不可达的错误</returns>
    public static Error Unavailable(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        // 框架自己的异常：带上它的错误码与转成的错误
        if (exception is FrameworkException framework)
        {
            return new Error(WorkflowErrors.StoreUnavailable, WorkflowMessages.StoreUnavailable, MessageArguments.Of(("reason", framework.Code)), framework.ToError());
        }

        // 其余异常：只带类型名，不带消息
        var type = exception.GetType();
        return new Error(WorkflowErrors.StoreUnavailable, WorkflowMessages.StoreUnavailable, MessageArguments.Of(("reason", type.FullName ?? type.Name)));
    }
}
