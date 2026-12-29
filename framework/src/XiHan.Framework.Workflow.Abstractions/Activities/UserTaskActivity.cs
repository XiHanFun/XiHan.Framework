// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Assignees;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Abstractions.Serialization;
using XiHan.Framework.Workflow.Abstractions.Tasks;
using XiHan.Framework.Workflow.Abstractions.Values;

namespace XiHan.Framework.Workflow.Abstractions.Activities;

/// <summary>
/// 用户任务
/// </summary>
/// <remarks>
/// 解析指派人（<c>Assignees</c>、<c>AssigneesExpression</c>、<c>AssigneeRules</c> 合并去重，<c>ExcludeStarter</c>），按 <c>CompletionPolicy</c>（Any / All / Sequential）给每个指派人一个 <c>UserTask</c> 书签（载荷 <c>title</c>、<c>formData</c>、<c>formKey</c>、<c>priority</c>、<c>dueAt</c>、<c>ccUserIds</c>），没有指派人时按 <c>EmptyAssigneeStrategy</c> 处理；<c>ReminderAfterSeconds</c> 另插一个 <c>Reminder</c> 书签由引擎周期发布提醒。完成时校验操作者与 <c>AllowedOutcomes</c>：<c>All</c> 按 <c>ApprovalThreshold</c>（人数或百分比，缺省全部）判定通过或拒绝，其他策略下非 <c>approved</c> 的结果立即完成节点；节点超时以 <c>timeout</c> 完成
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class UserTaskActivity : IResumableActivity
{
    /// <summary>
    /// 属性：指派人列表
    /// </summary>
    public const string AssigneesProperty = "Assignees";

    /// <summary>
    /// 属性：指派人表达式（列表或逗号分隔字符串）
    /// </summary>
    public const string AssigneesExpressionProperty = "AssigneesExpression";

    /// <summary>
    /// 属性：指派规则（<c>[{ type, values }]</c>）
    /// </summary>
    public const string AssigneeRulesProperty = "AssigneeRules";

    /// <summary>
    /// 属性：排除发起人
    /// </summary>
    public const string ExcludeStarterProperty = "ExcludeStarter";

    /// <summary>
    /// 属性：没有指派人时的策略
    /// </summary>
    public const string EmptyAssigneeStrategyProperty = "EmptyAssigneeStrategy";

    /// <summary>
    /// 属性：兜底指派规则
    /// </summary>
    public const string FallbackAssigneeRulesProperty = "FallbackAssigneeRules";

    /// <summary>
    /// 属性：完成策略
    /// </summary>
    public const string CompletionPolicyProperty = "CompletionPolicy";

    /// <summary>
    /// 属性
    /// </summary>
    /// <remarks>
    /// <c>All</c> 策略的通过阈值：正整数（人数）或 <c>"60%"</c>（百分比，按指派人数向上取整）；缺省全部指派人
    /// </remarks>
    public const string ApprovalThresholdProperty = "ApprovalThreshold";

    /// <summary>
    /// 属性：标题模板
    /// </summary>
    public const string TitleProperty = "Title";

    /// <summary>
    /// 属性：表单数据
    /// </summary>
    public const string FormDataProperty = "FormData";

    /// <summary>
    /// 属性：表单键（模板）
    /// </summary>
    public const string FormKeyProperty = "FormKey";

    /// <summary>
    /// 属性：优先级（整数）
    /// </summary>
    public const string PriorityProperty = "Priority";

    /// <summary>
    /// 属性：截止时长（秒，相对挂起时刻）
    /// </summary>
    public const string DueAfterSecondsProperty = "DueAfterSeconds";

    /// <summary>
    /// 属性
    /// </summary>
    /// <remarks>
    /// 截止时刻（ISO-8601 字符串，或求值为时刻的表达式）；优先于 <see cref="DueAfterSecondsProperty"/>
    /// </remarks>
    public const string DueAtProperty = "DueAt";

    /// <summary>
    /// 属性：提醒间隔秒数：每隔该时长发布一次 <c>workflow.task.reminder</c>，直至节点结束
    /// </summary>
    public const string ReminderAfterSecondsProperty = "ReminderAfterSeconds";

    /// <summary>
    /// 属性：抄送人
    /// </summary>
    public const string CcUserIdsProperty = "CcUserIds";

    /// <summary>
    /// 属性：抄送规则
    /// </summary>
    public const string CcRulesProperty = "CcRules";

    /// <summary>
    /// 属性
    /// </summary>
    /// <remarks>
    /// 允许的结果；缺省 <c>approved</c> / <c>rejected</c>
    /// </remarks>
    public const string AllowedOutcomesProperty = "AllowedOutcomes";

    /// <inheritdoc />
    public async ValueTask<Result<ActivityOutcome>> ExecuteAsync(ActivityContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        // 第一步：定指派人
        var planned = await PlanAssigneesAsync(context, cancellationToken).ConfigureAwait(false);
        // 来源解析失败，或没有指派人且策略是故障
        if (!planned.TryGetValue(out var plan))
        {
            return planned.Error!;
        }

        // 没有指派人且策略是自动通过或拒绝：不建任务，直接以该结果完成
        if (plan.AutoOutcome is { } autoOutcome)
        {
            return ActivityOutcome.Complete(label: autoOutcome);
        }

        var assignees = plan.Assignees;
        // 第二步：核对并渲染其余属性，有一个不合法就在建任务之前故障；完成策略写错不按缺省处理
        if (context.Property(CompletionPolicyProperty) is not null && !WorkflowValues.TryConvert<UserTaskCompletionPolicy>(context.Property(CompletionPolicyProperty), out _))
        {
            return ActivityFailures.UnknownValue(CompletionPolicyProperty, context.Property(CompletionPolicyProperty));
        }

        // 会签阈值写法不合法
        if (context.Property(ApprovalThresholdProperty) is { } thresholdNode && !TryParseApprovalThreshold(thresholdNode, out _, out _))
        {
            return ActivityFailures.NotThreshold(ApprovalThresholdProperty);
        }

        var policy = context.Property(CompletionPolicyProperty, UserTaskCompletionPolicy.Any);
        var title = context.RenderProperty(TitleProperty, context.Node.Title);
        // 标题的模板渲染失败
        if (!title.TryGetValue(out var titleText))
        {
            return title.Error!;
        }

        var formKey = context.RenderProperty(FormKeyProperty);
        // 表单键的模板渲染失败
        if (!formKey.TryGetValue(out var formKeyText))
        {
            return formKey.Error!;
        }

        int? priority = null;
        // 优先级可以不给，给了就必须是整数
        if (context.Property(PriorityProperty) is { } priorityNode)
        {
            if (!TryParsePriority(priorityNode, out var priorityValue))
            {
                return ActivityFailures.NotInteger(PriorityProperty);
            }

            priority = priorityValue;
        }

        // 截止时刻写法不合法或求值失败
        if (DueAt(context, out var dueAt) is { } dueError)
        {
            return dueError;
        }

        double? reminder = null;
        // 提醒可以不给，给了就必须是正的有限秒数
        if (context.Property(ReminderAfterSecondsProperty) is { } reminderNode)
        {
            if (!TryParseSeconds(reminderNode, out var interval))
            {
                return ActivityFailures.NotSeconds(ReminderAfterSecondsProperty);
            }

            // 提醒时刻超出日历的上限
            if (TryAfter(context.Clock.GetUtcNow(), interval, ReminderAfterSecondsProperty, out _) is { } overLimit)
            {
                return overLimit;
            }

            reminder = interval;
        }

        var resolver = context.Services.GetRequiredService<AssigneeResolver>();
        // 抄送人合并列表与规则两个来源
        var cc = await ResolveAssigneesAsync(context, resolver, CcUserIdsProperty, null, CcRulesProperty, cancellationToken).ConfigureAwait(false);
        // 抄送人解析失败
        if (!cc.TryGetValue(out var ccUserIds))
        {
            return cc.Error!;
        }

        // 第三步：任务信息与表决进度写进节点状态，恢复与撤销都以它为准
        var state = context.State;
        state[UserTaskPayloadKeys.Assignees] = Array(assignees);
        state[UserTaskPayloadKeys.Approved] = new JsonArray();
        state[UserTaskPayloadKeys.Rejected] = new JsonArray();
        state[UserTaskPayloadKeys.ClaimedBy] = null;
        state[UserTaskPayloadKeys.Policy] = policy.ToString();
        state[UserTaskPayloadKeys.History] = new JsonArray();
        state[UserTaskPayloadKeys.Title] = titleText;
        state[UserTaskPayloadKeys.FormData] = (context.Property(FormDataProperty) as JsonObject)?.DeepClone();
        state[UserTaskPayloadKeys.FormKey] = string.IsNullOrEmpty(formKeyText) ? null : formKeyText;
        state[UserTaskPayloadKeys.Priority] = priority is { } p ? JsonValue.Create(p) : null;
        state[UserTaskPayloadKeys.DueAt] = dueAt is { } at ? WorkflowTimeText.Format(at) : null;
        state[UserTaskPayloadKeys.CcUserIds] = Array(ccUserIds);

        // 第四步：顺序会签先只给第一个人建书签，其他策略给每个人各建一个
        var targets = policy == UserTaskCompletionPolicy.Sequential ? [assignees[0]] : assignees;
        var bookmarks = targets.Select(assignee => Bookmark(context, assignee)).ToList();
        if (reminder is { } seconds)
        {
            // 提醒书签由引擎处理：到期对本节点实例的每个任务书签发提醒事件并按间隔再排一次，节点结束时随其他书签一起清掉
            bookmarks.Add(ReminderBookmark(seconds, context.Clock.GetUtcNow()));
        }

        return ActivityOutcome.Suspend(bookmarks);
    }

    /// <inheritdoc />
    public ValueTask<Result<ActivityOutcome>> ResumeAsync(ActivityResumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var state = context.State;
        var history = (state[UserTaskPayloadKeys.History] as JsonArray)?.DeepClone() as JsonArray ?? [];
        // 节点级超时先到：记进历史，以 timeout 为结果正常完成，不算故障
        if (context.IsTimeout)
        {
            history.Add((JsonNode?)new JsonObject { [UserTaskPayloadKeys.Outcome] = UserTaskOutcomes.Timeout, ["at"] = context.Clock.GetUtcNow() });
            state[UserTaskPayloadKeys.History] = history;
            return ValueTask.FromResult(Result.Success(ActivityOutcome.Complete(label: UserTaskOutcomes.Timeout)));
        }

        var inputs = context.Inputs;
        var actor = Text(inputs, UserTaskPayloadKeys.ActorId);
        var outcome = Text(inputs, UserTaskPayloadKeys.Outcome);
        var allowed = WorkflowValues.ToStringList(context.Property(AllowedOutcomesProperty));
        // 没限定允许的结果：只认通过与拒绝
        if (allowed.Count == 0)
        {
            allowed = [UserTaskOutcomes.Approved, UserTaskOutcomes.Rejected];
        }

        // 结果缺失或不在允许范围：重建同一个书签（任务服务已先校验，这里是最后一道闸）
        if (string.IsNullOrWhiteSpace(outcome) || !allowed.Contains(outcome, StringComparer.OrdinalIgnoreCase))
        {
            return ValueTask.FromResult(Result.Success(ActivityOutcome.Suspend(new BookmarkRequest
            {
                Kind = BookmarkKinds.UserTask,
                Key = context.Bookmark.Key,
                Payload = WorkflowJson.CloneObject(context.Bookmark.Payload),
                CorrelationId = context.Bookmark.CorrelationId,
            })));
        }

        // 结果有效：在历史里记下这一票
        history.Add((JsonNode?)new JsonObject
        {
            [UserTaskPayloadKeys.ActorId] = actor,
            [UserTaskPayloadKeys.Outcome] = outcome,
            [UserTaskPayloadKeys.Comment] = Text(inputs, UserTaskPayloadKeys.Comment),
            ["at"] = context.Clock.GetUtcNow(),
        });
        state[UserTaskPayloadKeys.History] = history;

        // 操作者、结果与意见之外的输入是任务数据，作为节点输出
        var outputs = new JsonObject();
        foreach (var (key, value) in inputs)
        {
            // 操作者、结果、意见是办理信息，不当作业务变量输出
            if (key is not (UserTaskPayloadKeys.ActorId or UserTaskPayloadKeys.Outcome or UserTaskPayloadKeys.Comment))
            {
                outputs[key] = value?.DeepClone();
            }
        }

        // 按完成策略决定节点是继续等还是完成
        var assignees = WorkflowValues.ToStringList(state[UserTaskPayloadKeys.Assignees]);
        var policy = WorkflowValues.ConvertOr(state[UserTaskPayloadKeys.Policy], UserTaskCompletionPolicy.Any);
        if (!string.Equals(outcome, UserTaskOutcomes.Approved, StringComparison.OrdinalIgnoreCase))
        {
            // 会签下的拒绝只记入拒绝名单，按阈值判定能否继续；其他策略与自定义结果立即以该结果完成节点
            if (policy == UserTaskCompletionPolicy.All && string.Equals(outcome, UserTaskOutcomes.Rejected, StringComparison.OrdinalIgnoreCase))
            {
                var rejected = WorkflowValues.ToStringList(state[UserTaskPayloadKeys.Rejected]).ToList();
                // 同一个人只计一次拒绝
                if (!string.IsNullOrWhiteSpace(actor) && !rejected.Contains(actor, StringComparer.Ordinal))
                {
                    rejected.Add(actor);
                }

                state[UserTaskPayloadKeys.Rejected] = Array(rejected);
                return ValueTask.FromResult(DecideAll(context, assignees, WorkflowValues.ToStringList(state[UserTaskPayloadKeys.Approved]), rejected, outputs));
            }

            // 有一个非通过的结果就以它完成节点，引擎随之清掉其他人的书签
            return ValueTask.FromResult(Result.Success(ActivityOutcome.Complete(outputs, outcome.ToLowerInvariant())));
        }

        var approved = WorkflowValues.ToStringList(state[UserTaskPayloadKeys.Approved]).ToList();
        // 同一个人只计一次通过
        if (!string.IsNullOrWhiteSpace(actor) && !approved.Contains(actor, StringComparer.Ordinal))
        {
            approved.Add(actor);
        }

        state[UserTaskPayloadKeys.Approved] = Array(approved);
        // 通过的一票：按完成策略决定
        switch (policy)
        {
            // 会签：看通过数与阈值
            case UserTaskCompletionPolicy.All:
                return ValueTask.FromResult(DecideAll(context, assignees, approved, WorkflowValues.ToStringList(state[UserTaskPayloadKeys.Rejected]), outputs));
            case UserTaskCompletionPolicy.Sequential:
                // 顺序会签：还有下一位就轮到他，最后一位通过才完成
                var next = approved.Count;
                return ValueTask.FromResult(Result.Success(next < assignees.Count
                    ? ActivityOutcome.SuspendWithOutputs(outputs, Bookmark(context, assignees[next]))
                    : ActivityOutcome.Complete(outputs, UserTaskOutcomes.Approved)));
            default:
                // 任一人通过即完成
                return ValueTask.FromResult(Result.Success(ActivityOutcome.Complete(outputs, UserTaskOutcomes.Approved)));
        }
    }

    /// <summary>
    /// 给一个指派人的书签
    /// </summary>
    /// <remarks>
    /// 载荷取节点状态里的标题、表单、表单键、优先级、截止时刻与抄送
    /// </remarks>
    /// <param name="context">活动执行的上下文</param>
    /// <param name="assignee">指派人，作书签的键</param>
    /// <returns>用户任务书签的请求</returns>
    internal static BookmarkRequest Bookmark(ActivityContext context, string assignee) => Bookmark(context.State, assignee, context.Instance.CorrelationId);

    /// <summary>
    /// 按节点状态给一个指派人的书签
    /// </summary>
    /// <remarks>
    /// 撤销重新打开节点时用：节点状态里留着当初的标题、表单与截止时刻
    /// </remarks>
    /// <param name="state">节点状态</param>
    /// <param name="assignee">指派人，作书签的键</param>
    /// <param name="correlationId">实例的关联 ID；没有时为 <see langword="null"/></param>
    /// <returns>用户任务书签的请求</returns>
    internal static BookmarkRequest Bookmark(JsonObject state, string assignee, string? correlationId)
    {
        // 标题、表单与抄送总是写；表单键、优先级与截止时刻有值才写
        var payload = new JsonObject
        {
            [UserTaskPayloadKeys.Title] = state[UserTaskPayloadKeys.Title]?.DeepClone(),
            [UserTaskPayloadKeys.FormData] = state[UserTaskPayloadKeys.FormData]?.DeepClone(),
            [UserTaskPayloadKeys.CcUserIds] = state[UserTaskPayloadKeys.CcUserIds]?.DeepClone(),
        };
        CopyIfPresent(state, payload, UserTaskPayloadKeys.FormKey);
        CopyIfPresent(state, payload, UserTaskPayloadKeys.Priority);
        CopyIfPresent(state, payload, UserTaskPayloadKeys.DueAt);
        return new BookmarkRequest { Kind = BookmarkKinds.UserTask, Key = assignee, Payload = payload, CorrelationId = correlationId };
    }

    /// <summary>
    /// 提醒书签
    /// </summary>
    /// <remarks>
    /// 首次在 <paramref name="now"/> 之后 <paramref name="seconds"/> 秒到期
    /// </remarks>
    /// <param name="seconds">提醒间隔，秒，必须为正</param>
    /// <param name="now">当前时刻</param>
    /// <returns>提醒书签的请求，载荷里带着间隔供引擎排下一次</returns>
    internal static BookmarkRequest ReminderBookmark(double seconds, DateTimeOffset now) => new()
    {
        Kind = BookmarkKinds.Reminder,
        DueAt = now + TimeSpan.FromSeconds(seconds),
        Payload = new JsonObject { [UserTaskPayloadKeys.ReminderIntervalSeconds] = seconds },
    };

    /// <summary>
    /// 按节点属性定指派人
    /// </summary>
    /// <remarks>
    /// 合并三个来源、排除发起人；没有指派人时按 <see cref="EmptyAssigneeStrategyProperty"/> 处理：自动通过或拒绝时 <see cref="UserTaskAssigneePlan.AutoOutcome"/> 是结果、指派人为空，兜底规则也解析不出人或策略是故障时返回错误。执行与推演同一份规则
    /// </remarks>
    /// <param name="context">活动执行的上下文</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>指派人，或自动完成的结果；解析失败、策略写错或没有指派人时为错误</returns>
    internal static async ValueTask<Result<UserTaskAssigneePlan>> PlanAssigneesAsync(ActivityContext context, CancellationToken cancellationToken)
    {
        var resolver = context.Services.GetRequiredService<AssigneeResolver>();
        var resolved = await ResolveAssigneesAsync(context, resolver, AssigneesProperty, AssigneesExpressionProperty, AssigneeRulesProperty, cancellationToken).ConfigureAwait(false);
        // 任一来源解析失败：节点故障，不拿不全的名单派任务
        if (!resolved.TryGetValue(out var assignees))
        {
            return resolved.Error!;
        }

        // 要求排除发起人：从名单里去掉他，避免自己办理自己发起的
        if (context.Property(ExcludeStarterProperty, false) && context.Instance.StarterId is { } starter)
        {
            assignees = assignees.Where(assignee => !string.Equals(assignee, starter, StringComparison.Ordinal)).ToList();
        }

        // 有人可派：正常建任务
        if (assignees.Count > 0)
        {
            return new UserTaskAssigneePlan(assignees, null);
        }

        var strategy = context.Property(EmptyAssigneeStrategyProperty, EmptyAssigneeStrategy.Fault);
        // 没人可派：按策略处理，没配策略按故障；策略名写错是属性错误，不当作没配
        if (context.Property(EmptyAssigneeStrategyProperty) is not null && !WorkflowValues.TryConvert<EmptyAssigneeStrategy>(context.Property(EmptyAssigneeStrategyProperty), out _))
        {
            return ActivityFailures.UnknownValue(EmptyAssigneeStrategyProperty, context.Property(EmptyAssigneeStrategyProperty));
        }

        // 自动通过与自动拒绝直接定结果；兜底再按另一组规则找一次人
        switch (strategy)
        {
            case EmptyAssigneeStrategy.AutoApprove:
                return new UserTaskAssigneePlan([], UserTaskOutcomes.Approved);
            case EmptyAssigneeStrategy.AutoReject:
                return new UserTaskAssigneePlan([], UserTaskOutcomes.Rejected);
            case EmptyAssigneeStrategy.Fallback:
                var fallback = await ResolveAssigneesAsync(context, resolver, null, null, FallbackAssigneeRulesProperty, cancellationToken).ConfigureAwait(false);
                // 兜底规则解析失败
                if (!fallback.TryGetValue(out assignees))
                {
                    return fallback.Error!;
                }

                break;
        }

        // 策略是故障，或兜底也没找到人：报错，不留一个没人能办的任务
        return assignees.Count > 0
            ? new UserTaskAssigneePlan(assignees, null)
            : Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.TaskNoAssignee, MessageArguments.Of(("node", context.Node.Id)));
    }

    /// <summary>
    /// 解析 <see cref="ApprovalThresholdProperty"/>：正整数为人数，<c>"60%"</c> 为 1 到 100 的百分比
    /// </summary>
    /// <param name="node">属性的 JSON 值</param>
    /// <param name="isPercent">写成百分比为真，写成人数为假</param>
    /// <param name="value">人数或百分数；返回假时没有意义</param>
    /// <returns>写法合法为真</returns>
    internal static bool TryParseApprovalThreshold(JsonNode? node, out bool isPercent, out int value)
    {
        isPercent = false;
        value = 0;
        // 没写、写成 null、对象或数组：都不合法
        if (node is not JsonValue scalar)
        {
            return false;
        }

        var text = WorkflowValues.AsString(scalar).Trim();
        // 带百分号：1 到 100 的整数百分比
        if (text.EndsWith('%'))
        {
            isPercent = true;
            return int.TryParse(text[..^1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value is >= 1 and <= 100;
        }

        // 不带百分号：正整数人数，带小数的不算
        if (!WorkflowValues.TryDecimal(scalar, out var number) || number != decimal.Truncate(number) || number is < 1 or > int.MaxValue)
        {
            return false;
        }

        value = (int)number;
        return true;
    }

    /// <summary>
    /// 解析 <see cref="PriorityProperty"/>：整数（数字或数字字符串，不带小数）
    /// </summary>
    /// <param name="node">属性的 JSON 值</param>
    /// <param name="value">解析出的优先级；返回假时为 0</param>
    /// <returns>是 32 位整数为真</returns>
    internal static bool TryParsePriority(JsonNode? node, out int value)
    {
        value = 0;
        // 不是数字、带小数或超出 32 位整数范围
        if (node is not JsonValue scalar || !WorkflowValues.TryDecimal(scalar, out var number) || number != decimal.Truncate(number) || number is < int.MinValue or > int.MaxValue)
        {
            return false;
        }

        value = (int)number;
        return true;
    }

    /// <summary>
    /// 解析秒数属性（<see cref="DueAfterSecondsProperty"/>、<see cref="ReminderAfterSecondsProperty"/>）
    /// </summary>
    /// <remarks>
    /// 有限正数
    /// </remarks>
    /// <param name="node">属性的 JSON 值</param>
    /// <param name="seconds">解析出的秒数；返回假时没有意义</param>
    /// <returns>是正的有限数为真</returns>
    internal static bool TryParseSeconds(JsonNode? node, out double seconds)
    {
        seconds = 0;
        return WorkflowValues.TryConvert(node, out seconds) && double.IsFinite(seconds) && seconds > 0;
    }

    /// <summary>
    /// 从现在起若干秒之后的时刻
    /// </summary>
    /// <remarks>
    /// 等待、事件网关与用户任务的秒数属性共用
    /// </remarks>
    /// <param name="now">当前时刻</param>
    /// <param name="seconds">秒数，正的有限数</param>
    /// <param name="property">秒数所在的节点属性名，写进错误</param>
    /// <param name="dueAt">算出的时刻；返回错误时没有意义</param>
    /// <returns>时刻超出 <see cref="DateTimeOffset"/> 的范围时为属性错误，否则为 <see langword="null"/></returns>
    internal static Error? TryAfter(DateTimeOffset now, double seconds, string property, out DateTimeOffset dueAt)
    {
        var max = DateTimeOffset.MaxValue - now;
        // 先按秒数比较再换算：极大的秒数换成 TimeSpan、加到时刻上都会溢出
        if (seconds >= max.TotalSeconds)
        {
            dueAt = default;
            return ActivityFailures.SecondsOverLimit(property, max);
        }

        dueAt = now + TimeSpan.FromSeconds(seconds);
        return null;
    }

    /// <summary>
    /// 会签判定
    /// </summary>
    /// <remarks>
    /// 通过数达到阈值即通过；剩下未表态的人全部通过也到不了阈值即拒绝；否则继续挂起（合并本次变量、保留其余书签）
    /// </remarks>
    /// <param name="context">恢复上下文</param>
    /// <param name="assignees">当前的全部指派人</param>
    /// <param name="approved">已通过的人</param>
    /// <param name="rejected">已拒绝的人</param>
    /// <param name="outputs">这一票带来的节点输出</param>
    /// <returns>完成或继续挂起的结果；阈值写法不合法时为错误</returns>
    private static Result<ActivityOutcome> DecideAll(ActivityResumeContext context, IReadOnlyList<string> assignees, IReadOnlyList<string> approved, IReadOnlyList<string> rejected, JsonObject outputs)
    {
        var threshold = RequiredApprovals(context.Property(ApprovalThresholdProperty), assignees.Count);
        // 阈值写法不合法：节点故障
        if (!threshold.TryGetValue(out var required))
        {
            return threshold.Error!;
        }

        // 通过数够了：不等剩下的人，以通过完成
        if (approved.Count >= required)
        {
            return ActivityOutcome.Complete(outputs, UserTaskOutcomes.Approved);
        }

        // 剩下的人全部通过也不够：提前以拒绝完成
        if (assignees.Count - rejected.Count < required)
        {
            return ActivityOutcome.Complete(outputs, UserTaskOutcomes.Rejected);
        }

        // 还没有定局：继续等其余人的书签
        return ActivityOutcome.SuspendWithOutputs(outputs);
    }

    /// <summary>
    /// 按阈值属性与当前指派人数算出需要的通过人数
    /// </summary>
    /// <remarks>
    /// 缺省全部；百分比向上取整；人数阈值不超过指派人数、至少 1
    /// </remarks>
    /// <param name="property">阈值属性的 JSON 值；为 <see langword="null"/> 表示没配</param>
    /// <param name="assigneeCount">当前指派人数</param>
    /// <returns>需要的通过人数；写法不合法时为错误</returns>
    internal static Result<int> RequiredApprovals(JsonNode? property, int assigneeCount)
    {
        // 没配阈值：要求全部指派人通过
        if (property is null)
        {
            return assigneeCount;
        }

        // 写法不合法
        if (!TryParseApprovalThreshold(property, out var isPercent, out var value))
        {
            return ActivityFailures.NotThreshold(ApprovalThresholdProperty);
        }

        // 阈值在每次恢复时按当前指派人数重算：加签、转办后人数变了阈值也跟着变，人数阈值超过总人数时按全部处理
        var required = isPercent ? (int)Math.Ceiling(assigneeCount * value / 100m) : value;
        return Math.Clamp(required, 1, Math.Max(1, assigneeCount));
    }

    /// <summary>
    /// 按属性算出截止时刻
    /// </summary>
    /// <remarks>
    /// <see cref="DueAtProperty"/> 优先（合 RFC-0021「表达式」「时间」文法的字面值，否则按表达式求值，结果同样按这条文法读；ADR-0296），其次 <see cref="DueAfterSecondsProperty"/> 相对现在；都没有为空。属性不合法返回错误
    /// </remarks>
    /// <param name="context">活动执行的上下文</param>
    /// <param name="dueAt">截止时刻；没配或不合法时为 <see langword="null"/></param>
    /// <returns>属性错误；合法或没配为 <see langword="null"/></returns>
    private static Error? DueAt(ActivityContext context, out DateTimeOffset? dueAt)
    {
        dueAt = null;
        if (context.Property(DueAtProperty) is { } dueNode)
        {
            // 字面值与求值结果都只认时间文法：平台的日期解析会给只有时间的文本补上机器当天的日期（ADR-0296）
            if (WorkflowTimeText.TryRead(dueNode, out var fixedAt))
            {
                dueAt = fixedAt;
                return null;
            }

            var evaluated = context.EvaluateProperty(DueAtProperty);
            // 不是时刻字面值就当表达式；语法或求值失败
            if (!evaluated.TryGetValue(out var value))
            {
                return evaluated.Error!;
            }

            // 求值结果是时刻
            if (WorkflowTimeText.TryRead(value.OrNull(), out var evaluatedAt))
            {
                dueAt = evaluatedAt;
                return null;
            }

            return ActivityFailures.NotDateTime(DueAtProperty);
        }

        // 没给时刻才看相对时长
        if (context.Property(DueAfterSecondsProperty) is { } afterNode)
        {
            // 时长必须是正的有限秒数
            if (!TryParseSeconds(afterNode, out var seconds))
            {
                return ActivityFailures.NotSeconds(DueAfterSecondsProperty);
            }

            // 截止时刻超出日历的上限
            if (TryAfter(context.Clock.GetUtcNow(), seconds, DueAfterSecondsProperty, out var after) is { } overLimit)
            {
                return overLimit;
            }

            dueAt = after;
        }

        return null;
    }

    /// <summary>
    /// 合并三个来源的指派人
    /// </summary>
    /// <remarks>
    /// 列表属性、表达式属性、规则属性；裁剪、去重、保序
    /// </remarks>
    /// <param name="context">活动执行的上下文</param>
    /// <param name="resolver">指派规则解析器</param>
    /// <param name="listProperty">列表属性名；为 <see langword="null"/> 时不取这个来源</param>
    /// <param name="expressionProperty">表达式属性名；为 <see langword="null"/> 时不取这个来源</param>
    /// <param name="rulesProperty">规则属性名；为 <see langword="null"/> 时不取这个来源</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>合并后的用户 ID，可能为空列表；任一来源解析失败时为错误</returns>
    private static async ValueTask<Result<IReadOnlyList<string>>> ResolveAssigneesAsync(ActivityContext context, AssigneeResolver resolver, string? listProperty, string? expressionProperty, string? rulesProperty, CancellationToken cancellationToken)
    {
        var result = new List<string>();
        // 来源一：直接写的用户列表
        if (listProperty is not null)
        {
            result.AddRange(WorkflowValues.ToStringList(context.Property(listProperty)));
        }

        // 来源二：表达式，求值为列表或逗号分隔的文本
        if (expressionProperty is not null && context.Property(expressionProperty) is not null)
        {
            var evaluated = context.EvaluateProperty(expressionProperty);
            // 表达式语法或求值失败
            if (!evaluated.TryGetValue(out var value))
            {
                return evaluated.Error!;
            }

            result.AddRange(WorkflowValues.ToStringList(value.OrNull()));
        }

        // 来源三：指派规则
        if (rulesProperty is not null)
        {
            var parsed = AssigneeRule.Parse(context.Property(rulesProperty));
            // 规则的写法不合法
            if (!parsed.TryGetValue(out var rules))
            {
                return parsed.Error!;
            }

            // 有规则才交给解析器
            if (rules.Count > 0)
            {
                var resolved = await resolver.ResolveAsync(rules, context, cancellationToken).ConfigureAwait(false);
                // 规则没登记或解析失败：不以空名单掩盖
                if (!resolved.TryGetValue(out var fromRules))
                {
                    return resolved.Error!;
                }

                result.AddRange(fromRules);
            }
        }

        return result.Select(static assignee => assignee.Trim()).Where(static assignee => assignee.Length > 0).Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// 节点状态里的值非空时拷到载荷
    /// </summary>
    /// <param name="state">节点状态</param>
    /// <param name="payload">书签载荷，直接写入</param>
    /// <param name="key">两边共用的键</param>
    private static void CopyIfPresent(JsonObject state, JsonObject payload, string key)
    {
        // 没有值就不写这个键，载荷里不留 null
        if (state.TryGetPropertyValue(key, out var value) && value is not null)
        {
            payload[key] = value.DeepClone();
        }
    }

    /// <summary>
    /// 字符串数组
    /// </summary>
    /// <param name="values">字符串</param>
    /// <returns>新建的 JSON 数组</returns>
    private static JsonArray Array(IEnumerable<string> values) => new(values.Select(static value => (JsonNode?)JsonValue.Create(value)).ToArray());

    /// <summary>
    /// 读字符串输入
    /// </summary>
    /// <param name="inputs">恢复输入</param>
    /// <param name="key">输入的键</param>
    /// <returns>文本；没有这个键或不是标量时为空串</returns>
    private static string Text(JsonObject inputs, string key) => inputs.TryGetPropertyValue(key, out var value) && value is JsonValue scalar ? WorkflowValues.AsString(scalar) : string.Empty;
}
