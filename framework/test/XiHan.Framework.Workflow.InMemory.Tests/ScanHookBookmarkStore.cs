// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Abstractions.Storage;
using XiHan.Framework.Workflow.Abstractions.Tasks;

namespace XiHan.Framework.Workflow.InMemory.Tests;

/// <summary>
/// 扫描到期书签、存书签前先调用钩子的书签存储装饰器
/// </summary>
/// <remarks>
/// 扫描的钩子收到被扫描的分区（空为平台）；用例借它在轮询周期的某个分区扫描进行中切换应用状态。存书签的钩子收到要存的书签；引擎先删旧书签再存新的，用例借它停在两步之间。其余调用原样转给 Provider 的存储
/// </remarks>
/// <param name="inner">被装饰的存储</param>
/// <param name="onDue">扫描前调用；为 <see langword="null"/> 时直接扫描</param>
/// <param name="onSave">存书签前调用；为 <see langword="null"/> 时直接存</param>
internal sealed class ScanHookBookmarkStore(IWorkflowBookmarkStore inner, Func<string?, ValueTask>? onDue, Func<IReadOnlyList<WorkflowBookmark>, ValueTask>? onSave = null) : IWorkflowBookmarkStore
{
    /// <inheritdoc />
    public async ValueTask<Result<IReadOnlyList<WorkflowBookmark>>> DueAsync(string? tenantId, DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        // 用例要在扫描进行中做事：等它做完再扫描
        if (onDue is not null)
        {
            await onDue(tenantId).ConfigureAwait(false);
        }

        return await inner.DueAsync(tenantId, now, limit, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public ValueTask<Result<Maybe<WorkflowBookmark>>> FindAsync(string? tenantId, string id, CancellationToken cancellationToken) => inner.FindAsync(tenantId, id, cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<WorkflowBookmark>>> FindManyAsync(string? tenantId, IReadOnlyList<string> ids, CancellationToken cancellationToken) => inner.FindManyAsync(tenantId, ids, cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<WorkflowBookmark>>> ByInstanceAsync(string? tenantId, string instanceId, CancellationToken cancellationToken) => inner.ByInstanceAsync(tenantId, instanceId, cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<WorkflowBookmark>>> ByKindAndKeyAsync(string? tenantId, string kind, string key, CancellationToken cancellationToken) => inner.ByKindAndKeyAsync(tenantId, kind, key, cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<WorkflowBookmark>>> ListUserTasksAsync(string? tenantId, UserTaskQuery query, CancellationToken cancellationToken) => inner.ListUserTasksAsync(tenantId, query, cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result<long>> CountUserTasksAsync(string? tenantId, UserTaskQuery query, CancellationToken cancellationToken) => inner.CountUserTasksAsync(tenantId, query, cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<WorkflowBookmark>>> AvailableAsync(string? tenantId, string kind, string key, DateTimeOffset now, int limit, CancellationToken cancellationToken) => inner.AvailableAsync(tenantId, kind, key, now, limit, cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<WorkflowBookmark>>> BySignalAsync(string? tenantId, string signalName, string? correlationId, CancellationToken cancellationToken) => inner.BySignalAsync(tenantId, signalName, correlationId, cancellationToken);

    /// <inheritdoc />
    public async ValueTask<Result> SaveAsync(string? tenantId, IReadOnlyList<WorkflowBookmark> bookmarks, CancellationToken cancellationToken)
    {
        // 用例要停在旧书签已删、新书签未存的时候：等它放行再存
        if (onSave is not null)
        {
            await onSave(bookmarks).ConfigureAwait(false);
        }

        return await inner.SaveAsync(tenantId, bookmarks, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public ValueTask<Result> DeleteAsync(string? tenantId, IReadOnlyList<string> ids, CancellationToken cancellationToken) => inner.DeleteAsync(tenantId, ids, cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result> DeleteByInstanceAsync(string? tenantId, IReadOnlyList<string> instanceIds, CancellationToken cancellationToken) => inner.DeleteByInstanceAsync(tenantId, instanceIds, cancellationToken);
}
