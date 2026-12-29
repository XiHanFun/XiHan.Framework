// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Storage;

namespace XiHan.Framework.Workflow.Abstractions.Definitions;

/// <summary>
/// 定义按名字的解析，目录与引擎共用
/// </summary>
/// <remarks>
/// 只在调用方的分区里解析（平台或该租户）：没有全局定义，也不退回到别的分区（ADR-0077 推翻了 ADR-0066 第 5 节的全局定义）
/// </remarks>
internal static class WorkflowDefinitionNamespace
{
    /// <summary>
    /// 在分区里按名字（可带版本）找已发布定义
    /// </summary>
    /// <remarks>
    /// 没给版本取最新已发布的；给了版本只认已发布的那一版
    /// </remarks>
    /// <param name="store">定义存储</param>
    /// <param name="tenantId">分区：租户 ID，为 <see langword="null"/> 表示平台</param>
    /// <param name="name">定义名</param>
    /// <param name="version">版本号；为 <see langword="null"/> 时取最新已发布版本</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>已发布的定义；没有或该版本没发布为无值，读存储失败时为错误</returns>
    public static async ValueTask<Result<Maybe<WorkflowDefinition>>> FindPublishedAsync(IWorkflowDefinitionStore store, string? tenantId, WorkflowName name, int? version, CancellationToken cancellationToken)
    {
        // 没指定版本：取版本号最大的已发布定义
        if (version is null)
        {
            return await store.FindLatestPublishedAsync(tenantId, name, cancellationToken).ConfigureAwait(false);
        }

        var found = await store.FindAsync(tenantId, name, version.Value, cancellationToken).ConfigureAwait(false);
        // 读存储失败
        if (!found.TryGetValue(out var maybe))
        {
            return found.Error!;
        }

        // 指定的版本存在但没发布（草稿、停用、归档）：按没有处理
        return maybe.TryGetValue(out var definition) && definition.Status == WorkflowDefinitionStatus.Published ? Maybe.Some(definition) : Maybe.None<WorkflowDefinition>();
    }
}
