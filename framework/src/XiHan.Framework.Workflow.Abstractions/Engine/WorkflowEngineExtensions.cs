// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Instances;

namespace XiHan.Framework.Workflow.Abstractions.Engine;

/// <summary>
/// 单实例的控制操作：批量方法的特例
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public static class WorkflowEngineExtensions
{
    /// <summary>
    /// 挂起一个实例
    /// </summary>
    /// <param name="engine">引擎</param>
    /// <param name="instanceId">实例 ID</param>
    /// <param name="reason">挂起原因，写进实例与事件；没有给 <see langword="null"/></param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>挂起后的实例；实例不存在或不在运行中时为错误</returns>
    public static async ValueTask<Result<WorkflowInstance>> SuspendAsync(this IWorkflowEngine engine, string instanceId, string? reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(engine);
        return (await engine.SuspendAsync([instanceId], reason, cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// 恢复一个挂起的实例
    /// </summary>
    /// <param name="engine">引擎</param>
    /// <param name="instanceId">实例 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>恢复后的实例；实例不存在或没有挂起时为错误</returns>
    public static async ValueTask<Result<WorkflowInstance>> ResumeInstanceAsync(this IWorkflowEngine engine, string instanceId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(engine);
        return (await engine.ResumeInstancesAsync([instanceId], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// 取消一个实例
    /// </summary>
    /// <param name="engine">引擎</param>
    /// <param name="instanceId">实例 ID</param>
    /// <param name="reason">取消原因，写进实例与事件；没有给 <see langword="null"/></param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>取消后的实例，早已结束的原样返回；实例不存在时为错误</returns>
    public static async ValueTask<Result<WorkflowInstance>> CancelAsync(this IWorkflowEngine engine, string instanceId, string? reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(engine);
        return (await engine.CancelAsync([instanceId], reason, cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// 终止一个实例
    /// </summary>
    /// <param name="engine">引擎</param>
    /// <param name="instanceId">实例 ID</param>
    /// <param name="reason">终止原因，写进实例与事件；没有给 <see langword="null"/></param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>终止后的实例，早已结束的原样返回；实例不存在时为错误</returns>
    public static async ValueTask<Result<WorkflowInstance>> TerminateAsync(this IWorkflowEngine engine, string instanceId, string? reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(engine);
        return (await engine.TerminateAsync([instanceId], reason, cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// 重试一个故障实例
    /// </summary>
    /// <param name="engine">引擎</param>
    /// <param name="instanceId">实例 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>从故障节点重新执行后的实例；实例不存在、没有故障或找不到故障节点时为错误</returns>
    public static async ValueTask<Result<WorkflowInstance>> RetryAsync(this IWorkflowEngine engine, string instanceId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(engine);
        return (await engine.RetryAsync([instanceId], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// 改一个实例的变量
    /// </summary>
    /// <param name="engine">引擎</param>
    /// <param name="update">哪个实例、要合并与要删除的变量</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>改过变量的实例；实例不存在、已结束或变量超过上限时为错误</returns>
    public static async ValueTask<Result<WorkflowInstance>> SetVariablesAsync(this IWorkflowEngine engine, WorkflowVariableUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(engine);
        return (await engine.SetVariablesAsync([update], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// 跳转一个实例
    /// </summary>
    /// <param name="engine">引擎</param>
    /// <param name="jump">哪个实例、跳到哪个节点、顺带合并的变量与操作者</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>从目标节点执行后的实例；实例不存在、状态不允许或没有目标节点时为错误</returns>
    public static async ValueTask<Result<WorkflowInstance>> JumpAsync(this IWorkflowEngine engine, WorkflowJump jump, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(engine);
        return (await engine.JumpAsync([jump], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// 迁移一个实例
    /// </summary>
    /// <param name="engine">引擎</param>
    /// <param name="migration">哪个实例、迁到哪个定义版本</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>改用目标定义的实例；实例不存在或已结束、没有目标定义、未结束的节点在目标里对不上时为错误</returns>
    public static async ValueTask<Result<WorkflowInstance>> MigrateAsync(this IWorkflowEngine engine, WorkflowMigration migration, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(engine);
        return (await engine.MigrateAsync([migration], cancellationToken).ConfigureAwait(false))[0];
    }
}
