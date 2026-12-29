// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Kernel.Capabilities;

/// <summary>
/// 能力图谱求解（RFC-0002）
/// </summary>
/// <remarks>
/// 按能力 ID 与接口版本把每个 <c>requires</c> 绑定到唯一提供者，拓扑排序，报错可解释
/// </remarks>
internal static class CapabilityResolver
{
    /// <summary>
    /// 求解
    /// </summary>
    /// <param name="manifests">参与装配的全部清单，包含内核清单</param>
    /// <param name="providerSelections">显式指定的提供者：能力 ID → 清单 ID</param>
    /// <returns>依赖在前的节点序列与每项能力选中的提供者</returns>
    /// <exception cref="FrameworkException">
    /// <see cref="KernelErrors.DuplicateManifest"/>、<see cref="KernelErrors.MissingCapability"/>、<see cref="KernelErrors.CapabilityVersionConflict"/>、
    /// <see cref="KernelErrors.AmbiguousProvider"/>、<see cref="KernelErrors.CircularCapability"/>
    /// </exception>
    public static ResolvedGraph Resolve(IReadOnlyList<Manifest> manifests, IReadOnlyDictionary<string, string>? providerSelections = null)
    {
        ArgumentNullException.ThrowIfNull(manifests);
        providerSelections ??= new Dictionary<string, string>(StringComparer.Ordinal);

        // 每份清单建一个节点，同时核对清单 ID 不重复
        var nodes = new Dictionary<string, ResolvedNode>(StringComparer.Ordinal);
        foreach (var manifest in manifests)
        {
            if (!nodes.TryAdd(manifest.Id, new ResolvedNode(manifest)))
            {
                throw new FrameworkException(KernelErrors.DuplicateManifest, $"Manifest ID '{manifest.Id}' is declared more than once.");
            }
        }

        // 第一遍：为每条 requires 选提供者并建边。同一能力只记录第一次选中的提供者，后续依赖者复用同一结果
        // 有人依赖（且解析到了提供者）的能力记为被要求的；配置或代码指定了提供者的能力同样是被要求的，回填时一并判定
        var providers = new Dictionary<string, ResolvedNode>(StringComparer.Ordinal);
        var demanded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in nodes.Values)
        {
            foreach (var requirement in node.Manifest.Requires)
            {
                var provider = Select(node, requirement, nodes.Values, providerSelections);
                // 可选依赖没有可用的提供者：只记为缺失，不建边，继续处理下一条
                if (provider is null)
                {
                    node.AddMissingOptional(requirement);
                    continue;
                }

                node.AddDependency(provider);
                providers.TryAdd(requirement.Id, provider);
                demanded.Add(requirement.Id);
            }
        }

        // 没有被任何人依赖的能力也按同一规则选出提供者：显式 Provider 优先，其次唯一的 default，否则要求配置指定
        foreach (var group in nodes.Values
                     .SelectMany(static n => n.Manifest.Provides.Select(p => (p.Id, Node: n)))
                     .GroupBy(static x => x.Id, StringComparer.Ordinal))
        {
            // 前面没人用到的能力才在这里选，已选过的保持原结果
            if (!providers.ContainsKey(group.Key))
            {
                providers[group.Key] = Choose(group.Key, group.Select(static x => x.Node).ToList(), selections: providerSelections, what: $"Capability '{group.Key}'");
            }
        }

        // 把选中结果回填到节点：未被任何能力选中的节点将被宿主视为 shadowed，不装配
        // 没人依赖、也没人指定的能力只是兜底选出：照样算选中，但不是被要求的（特性可据此放宽跨能力的一致性约束）
        foreach (var (capabilityId, provider) in providers)
        {
            provider.AddSelected(capabilityId, demanded.Contains(capabilityId) || providerSelections.ContainsKey(capabilityId));
        }

        // 最后按依赖关系排序：被依赖的节点先装配
        var ordered = Sort(manifests.Select(m => nodes[m.Id]).ToList());
        return new ResolvedGraph(ordered, providers);
    }

    /// <summary>
    /// 为一条 <c>requires</c> 选提供者
    /// </summary>
    /// <remarks>
    /// 配置指定优先；无配置时按候选数与角色决定；可选依赖缺失返回 <see langword="null"/>
    /// </remarks>
    /// <param name="requester">声明该依赖的节点，仅用于错误信息</param>
    /// <param name="requirement">待满足的依赖</param>
    /// <param name="all">全部节点</param>
    /// <param name="selections">配置或代码显式指定的提供者</param>
    /// <returns>选中的提供者；可选依赖无法满足时为 <see langword="null"/></returns>
    private static ResolvedNode? Select(ResolvedNode requester, CapabilityRequirement requirement, IEnumerable<ResolvedNode> all, IReadOnlyDictionary<string, string> selections)
    {
        // sameId 用于区分"没人提供"与"有人提供但版本不符"，后者报版本冲突并列出双方版本
        var sameId = all.Where(n => n.Manifest.Provides.Any(p => string.Equals(p.Id, requirement.Id, StringComparison.Ordinal))).ToList();
        var candidates = sameId.Where(n => n.Manifest.Provides.Any(requirement.IsSatisfiedBy)).ToList();

        // 配置或代码指定了提供者：只认它，不再按候选数与角色挑选
        if (selections.TryGetValue(requirement.Id, out var selectedId))
        {
            var selected = candidates.FirstOrDefault(n => string.Equals(n.Manifest.Id, selectedId, StringComparison.Ordinal));
            if (selected is not null)
            {
                return selected;
            }

            // 配置指向了不存在或版本不符的清单：必需依赖直接失败；可选依赖这里先按缺失处理，
            // 清单存在只是版本不符时到此为止，指向的清单根本不提供这个能力时，随后为全部能力选提供者会按配置错误失败
            if (!requirement.Optional)
            {
                throw new FrameworkException(
                    KernelErrors.MissingCapability,
                    $"Configuration selects '{selectedId}' to provide '{requirement.Id}', but it does not exist or does not provide '{requirement}'. Candidates: {Describe(candidates)}.");
            }

            return null;
        }

        // 没有版本匹配的提供者：分可选、版本不符、完全没有三种情况处理
        if (candidates.Count == 0)
        {
            // 可选依赖允许缺失，由调用方记录下来
            if (requirement.Optional)
            {
                return null;
            }

            // 有清单提供同名能力但接口版本不同：报版本冲突，并列出各自提供的版本
            if (sameId.Count > 0)
            {
                var offered = string.Join(", ", sameId.Select(n => $"'{n.Manifest.Id}' provides '{n.Manifest.Provides.First(p => p.Id == requirement.Id)}'"));
                throw new FrameworkException(KernelErrors.CapabilityVersionConflict, $"'{requester.Manifest.Id}' requires '{requirement}', but {offered}.");
            }

            throw new FrameworkException(KernelErrors.MissingCapability, $"'{requester.Manifest.Id}' requires '{requirement}', but no manifest provides it.");
        }

        return Choose(requirement.Id, candidates, selections: null, what: $"'{requester.Manifest.Id}' requires '{requirement}', which");
    }

    /// <summary>
    /// 在候选里选一个
    /// </summary>
    /// <remarks>
    /// 配置指定 → 唯一的显式 Provider → 唯一的 default → 否则多候选未指定
    /// </remarks>
    /// <param name="capabilityId">能力 ID</param>
    /// <param name="candidates">提供该能力且版本匹配的节点</param>
    /// <param name="selections">显式指定的提供者；<see langword="null"/> 表示调用方已处理过配置指定</param>
    /// <param name="what">错误信息的主语，描述是谁需要这个能力</param>
    /// <returns>选中的提供者节点；指定的不在候选里、或有多个候选分不出时抛异常</returns>
    private static ResolvedNode Choose(string capabilityId, IReadOnlyList<ResolvedNode> candidates, IReadOnlyDictionary<string, string>? selections, string what)
    {
        // 指定了提供者：必须在候选里，指向别处属于配置错误，直接失败
        if (selections is not null && selections.TryGetValue(capabilityId, out var selectedId))
        {
            var selected = candidates.FirstOrDefault(n => string.Equals(n.Manifest.Id, selectedId, StringComparison.Ordinal));
            if (selected is not null)
            {
                return selected;
            }

            throw new FrameworkException(
                KernelErrors.MissingCapability,
                $"Configuration selects '{selectedId}' to provide '{capabilityId}', but it does not exist or does not provide '{capabilityId}'. Candidates: {Describe(candidates)}.");
        }

        // default 角色只在没有任何显式 Provider 时参与竞争；有显式 Provider 时 default 被顶替
        var explicitProviders = candidates.Where(static n => n.Manifest.Role != ManifestRole.Default).ToList();
        var pool = explicitProviders.Count > 0 ? explicitProviders : candidates;
        // 只剩一个候选：没有歧义，直接选中
        if (pool.Count == 1)
        {
            return pool[0];
        }

        throw new FrameworkException(
            KernelErrors.AmbiguousProvider,
            $"{what} has more than one candidate provider and none is selected: {Describe(pool)}. Specify a manifest ID with the configuration key 'XiHan:Providers:{capabilityId}'.");
    }

    /// <summary>
    /// 对节点做深度优先拓扑排序：被依赖者在前，输入顺序作为同层次的次序，保证结果确定
    /// </summary>
    /// <param name="nodes">全部节点，顺序为清单的传入顺序</param>
    /// <returns>依赖在前、依赖者在后的节点序列</returns>
    private static List<ResolvedNode> Sort(List<ResolvedNode> nodes)
    {
        var ordered = new List<ResolvedNode>(nodes.Count);
        var visited = new HashSet<ResolvedNode>();
        var path = new List<ResolvedNode>();

        foreach (var node in nodes)
        {
            Visit(node, visited, path, ordered);
        }

        return ordered;
    }

    /// <summary>
    /// 深度优先访问一个节点
    /// </summary>
    /// <remarks>
    /// 先输出其全部依赖，再输出自身；沿当前路径再次遇到同一节点即为环
    /// </remarks>
    /// <param name="node">当前节点</param>
    /// <param name="visited">已完成输出的节点</param>
    /// <param name="path">当前递归路径，用于检测环并给出可读的环路</param>
    /// <param name="ordered">输出序列</param>
    private static void Visit(ResolvedNode node, HashSet<ResolvedNode> visited, List<ResolvedNode> path, List<ResolvedNode> ordered)
    {
        // 已经输出过：其他节点先依赖到了它，不重复处理
        if (visited.Contains(node))
        {
            return;
        }

        // 节点出现在当前路径上说明依赖成环；从首次出现处截取路径，报错时打印完整环路
        var cycleStart = path.IndexOf(node);
        if (cycleStart >= 0)
        {
            var cycle = path.Skip(cycleStart).Append(node).Select(static n => n.Manifest.Id);
            throw new FrameworkException(KernelErrors.CircularCapability, $"Capability dependencies form a cycle: {string.Join(" -> ", cycle)}.");
        }

        // 先把自身压入当前路径，再逐个访问依赖，最后输出自身
        path.Add(node);
        foreach (var dependency in node.Dependencies)
        {
            Visit(dependency, visited, path, ordered);
        }

        path.RemoveAt(path.Count - 1);
        visited.Add(node);
        ordered.Add(node);
    }

    /// <summary>
    /// 把节点列表格式化为错误信息里的清单 ID 列表
    /// </summary>
    /// <remarks>
    /// 空列表输出 <c>none</c>
    /// </remarks>
    /// <param name="nodes">要列出的节点</param>
    /// <returns>逗号分隔、带单引号的清单 ID</returns>
    private static string Describe(IEnumerable<ResolvedNode> nodes)
    {
        var ids = nodes.Select(static n => $"'{n.Manifest.Id}'").ToList();
        return ids.Count == 0 ? "none" : string.Join(", ", ids);
    }
}
