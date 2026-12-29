// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Activities;

namespace XiHan.Framework.Workflow.Abstractions.Assignees;

/// <summary>
/// 指派规则解析
/// </summary>
/// <remarks>
/// 按类型找 Provider（不区分大小写，同类型两个 Provider 是编程错误），结果裁剪、去重、保序。作用域服务
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class AssigneeResolver
{
    /// <summary>
    /// 规则类型 → Provider
    /// </summary>
    private readonly Dictionary<string, IAssigneeProvider> _providers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="providers">登记的全部指派规则 Provider，每种规则类型只能有一个</param>
    public AssigneeResolver(IEnumerable<IAssigneeProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        // 同一规则类型登记两个 Provider 是装配错误：不知道该用哪个，直接抛出
        foreach (var provider in providers)
        {
            if (!_providers.TryAdd(provider.RuleType, provider))
            {
                throw new ArgumentException($"Assignee rule type '{provider.RuleType}' is registered more than once.", nameof(providers));
            }
        }
    }

    /// <summary>
    /// 已登记的规则类型
    /// </summary>
    public IReadOnlyCollection<string> RuleTypes => _providers.Keys;

    /// <summary>
    /// 是否登记了该类型
    /// </summary>
    /// <param name="ruleType">规则类型</param>
    /// <returns>已登记为真；<see langword="null"/> 为假</returns>
    public bool Supports(string ruleType) => ruleType is not null && _providers.ContainsKey(ruleType);

    /// <summary>
    /// 校验一组规则
    /// </summary>
    /// <remarks>
    /// 每条问题一个错误（空表示合法）：未登记的类型是 <see cref="WorkflowErrors.TypeNotRegistered"/>（消息键 <see cref="WorkflowMessages.AssigneeRuleUnknown"/>），Provider 拒绝的参数是 Provider 给的错误原样（带消息键时按调用方的区域翻译，ADR-0106）
    /// </remarks>
    /// <param name="rules">要校验的规则</param>
    /// <returns>每条问题一个错误；全部合法时为空列表</returns>
    public IReadOnlyList<Error> Validate(IEnumerable<AssigneeRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var errors = new List<Error>();
        // 逐条校验并收集全部问题，不在第一条就停
        foreach (var rule in rules)
        {
            // 没有登记这种规则：没有 Provider 能校验它，看下一条
            if (!_providers.TryGetValue(rule.Type, out var provider))
            {
                errors.Add(Error.NotFound(WorkflowErrors.TypeNotRegistered, WorkflowMessages.AssigneeRuleUnknown, MessageArguments.Of(("type", rule.Type))));
                continue;
            }

            var validated = provider.Validate(rule);
            // Provider 认为参数不合法
            if (validated.IsFailure)
            {
                errors.Add(validated.Error!);
            }
        }

        return errors;
    }

    /// <summary>
    /// 解析一组规则的指派人
    /// </summary>
    /// <param name="rules">要解析的规则</param>
    /// <param name="activity">规则所在节点的执行上下文</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>各规则的指派人合在一起，裁剪、去重、保序；规则没登记或解析失败时为错误</returns>
    public async ValueTask<Result<IReadOnlyList<string>>> ResolveAsync(IReadOnlyList<AssigneeRule> rules, ActivityContext activity, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(activity);
        var result = new List<string>();
        // 按规则的次序逐条解析；任一条失败整体就失败，不给出不全的名单
        foreach (var rule in rules)
        {
            // 没有登记这种规则
            if (!_providers.TryGetValue(rule.Type, out var provider))
            {
                return Error.NotFound(WorkflowErrors.TypeNotRegistered, WorkflowMessages.AssigneeRuleUnknown, MessageArguments.Of(("type", rule.Type)));
            }

            var resolved = await provider.ResolveAsync(new AssigneeResolution(rule, activity), cancellationToken).ConfigureAwait(false);
            // Provider 解析失败（如数据不可用）
            if (!resolved.TryGetValue(out var assignees))
            {
                return resolved.Error!;
            }

            result.AddRange(assignees);
        }

        return result.Select(static assignee => assignee.Trim()).Where(static assignee => assignee.Length > 0).Distinct(StringComparer.Ordinal).ToList();
    }
}
