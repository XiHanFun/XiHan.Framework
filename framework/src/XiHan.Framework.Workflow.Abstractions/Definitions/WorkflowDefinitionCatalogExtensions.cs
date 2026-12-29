// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Definitions;

/// <summary>
/// 单个定义的生命周期操作：批量方法的特例
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public static class WorkflowDefinitionCatalogExtensions
{
    /// <summary>
    /// 发布一个定义
    /// </summary>
    /// <param name="catalog">定义目录</param>
    /// <param name="id">定义 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>发布后的定义；不存在、不是 Draft 或校验不通过时为错误</returns>
    public static async ValueTask<Result<WorkflowDefinition>> PublishAsync(this IWorkflowDefinitionCatalog catalog, string id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return (await catalog.PublishAsync([id], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// 停用一个定义
    /// </summary>
    /// <param name="catalog">定义目录</param>
    /// <param name="id">定义 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>停用后的定义；不存在或不是 Published 时为错误</returns>
    public static async ValueTask<Result<WorkflowDefinition>> DisableAsync(this IWorkflowDefinitionCatalog catalog, string id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return (await catalog.DisableAsync([id], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// 归档一个定义
    /// </summary>
    /// <param name="catalog">定义目录</param>
    /// <param name="id">定义 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>归档后的定义；不存在时为错误</returns>
    public static async ValueTask<Result<WorkflowDefinition>> ArchiveAsync(this IWorkflowDefinitionCatalog catalog, string id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return (await catalog.ArchiveAsync([id], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// 删除一个定义
    /// </summary>
    /// <param name="catalog">定义目录</param>
    /// <param name="id">定义 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>删除成功为成功；不存在或不是 Draft 时为错误</returns>
    public static async ValueTask<Result> DeleteAsync(this IWorkflowDefinitionCatalog catalog, string id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return (await catalog.DeleteAsync([id], cancellationToken).ConfigureAwait(false))[0];
    }
}
