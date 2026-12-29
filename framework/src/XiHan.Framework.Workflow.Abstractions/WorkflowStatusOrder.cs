// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Definitions;
using XiHan.Framework.Workflow.Abstractions.Instances;

namespace XiHan.Framework.Workflow.Abstractions;

/// <summary>
/// 状态在生命周期里的序号：列表按状态排序时比较它
/// </summary>
/// <remarks>
/// 顺序照 RFC-0021「列表排序」（ADR-0103）：定义草稿 0、已发布 1、已停用 2、已归档 3；实例运行中 1、已挂起 2、已完成 3、已取消 4、故障 5、已终止 6。显式列出而不是取枚举的整数值：枚举的数值是公开 API，排序的先后是另一份约定，新增状态时各自决定。存储实现共用这一份：内存实现按它比较，数据库实现把它存进行的 <c>StatusOrder</c> 列；新增状态时只改这里，已有 Provider 随之得到新序号（ADR-0162）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class WorkflowStatusOrder
{
    /// <summary>
    /// 定义状态的序号
    /// </summary>
    /// <param name="status">定义状态</param>
    /// <returns>序号，越小越靠前</returns>
    public static int Of(WorkflowDefinitionStatus status) => status switch
    {
        WorkflowDefinitionStatus.Draft => 0,
        WorkflowDefinitionStatus.Published => 1,
        WorkflowDefinitionStatus.Disabled => 2,
        WorkflowDefinitionStatus.Archived => 3,
        // 新增状态时漏了序号会在这里报出来
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, $"The workflow definition status '{status}' has no lifecycle order."),
    };

    /// <summary>
    /// 实例状态的序号
    /// </summary>
    /// <param name="status">实例状态</param>
    /// <returns>序号，越小越靠前</returns>
    public static int Of(WorkflowInstanceStatus status) => status switch
    {
        WorkflowInstanceStatus.Running => 1,
        WorkflowInstanceStatus.Suspended => 2,
        WorkflowInstanceStatus.Completed => 3,
        WorkflowInstanceStatus.Canceled => 4,
        WorkflowInstanceStatus.Faulted => 5,
        WorkflowInstanceStatus.Terminated => 6,
        // 新增状态时漏了序号会在这里报出来
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, $"The workflow instance status '{status}' has no lifecycle order."),
    };
}
