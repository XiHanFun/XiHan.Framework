// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Database.Entities;

/// <summary>
/// 节点实例存储行的公共列
/// </summary>
/// <remarks>
/// 按实例查询与按开始时间排序用的列，整份节点实例在 JSON 文档里；删实例时级联删除。两张表共用它：租户分区的 <see cref="WorkflowNodeInstanceRecord"/> 与平台分区的 <see cref="PlatformWorkflowNodeInstanceRecord"/>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public abstract class WorkflowNodeInstanceRow : IEntity<string>
{
    /// <inheritdoc />
    [StringLength(128)]
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// 所属实例 ID
    /// </summary>
    [StringLength(128)]
    public string InstanceId { get; set; } = string.Empty;

    /// <summary>
    /// 开始时间
    /// </summary>
    public DateTimeOffset StartedAt { get; set; }

    /// <summary>
    /// 写入序号：同刻排序的次关键字，首次写入时由存储分配，整体替换保留
    /// </summary>
    public long Sequence { get; set; }

    /// <summary>
    /// 整份节点实例的 JSON
    /// </summary>
    /// <remarks>
    /// 长文本列
    /// </remarks>
    [LongText]
    public string Document { get; set; } = string.Empty;
}
