// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Kernel.Capabilities;

/// <summary>
/// 能力解析的结果
/// </summary>
/// <remarks>
/// 拓扑有序的节点与每个能力选中的提供者。<c>xihan graph</c> 与启动日志打印同一份
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class ResolvedGraph
{
    /// <summary>
    /// 按清单 ID 索引的节点，供索引器与 <see cref="Contains"/> 使用
    /// </summary>
    private readonly Dictionary<string, ResolvedNode> _byId;

    /// <summary>
    /// 创建已解析图
    /// </summary>
    /// <remarks>
    /// 只由 <see cref="CapabilityResolver"/> 调用，节点必须已拓扑排序
    /// </remarks>
    /// <param name="nodes">拓扑有序的节点</param>
    /// <param name="providers">每个能力 ID 选中的提供者</param>
    internal ResolvedGraph(IReadOnlyList<ResolvedNode> nodes, IReadOnlyDictionary<string, ResolvedNode> providers)
    {
        Nodes = nodes;
        Providers = providers;
        _byId = nodes.ToDictionary(static n => n.Manifest.Id, StringComparer.Ordinal);
    }

    /// <summary>
    /// 拓扑有序的节点，被依赖者在前，内核总在最前
    /// </summary>
    public IReadOnlyList<ResolvedNode> Nodes { get; }

    /// <summary>
    /// 每个能力 ID 选中的提供者
    /// </summary>
    public IReadOnlyDictionary<string, ResolvedNode> Providers { get; }

    /// <summary>
    /// 按清单 ID 取节点
    /// </summary>
    public ResolvedNode this[string manifestId]
        => _byId.TryGetValue(manifestId, out var node) ? node : throw new KeyNotFoundException($"The resolved graph does not contain manifest '{manifestId}'.");

    /// <summary>
    /// 是否包含清单
    /// </summary>
    /// <param name="manifestId">清单 ID，区分大小写</param>
    /// <returns>图里有这份清单为真，被顶替的节点也算在内</returns>
    public bool Contains(string manifestId) => _byId.ContainsKey(manifestId);

    /// <summary>
    /// 打印已解析图：一个节点一段，列出提供与依赖的去向
    /// </summary>
    /// <returns>多行文本，换行用 LF</returns>
    public string Describe()
    {
        var builder = new StringBuilder();
        // 首行是清单 ID 与版本，后面标出默认实现与被顶替的节点
        foreach (var node in Nodes)
        {
            builder.Append(node.Manifest.Id).Append(' ').Append(node.Manifest.Version);
            // 默认角色的实现
            if (node.Manifest.Role == ManifestRole.Default)
            {
                builder.Append(" (default)");
            }

            // 没有任何能力选中它：不会装配
            if (node.IsShadowed)
            {
                builder.Append(" (shadowed)");
            }

            builder.Append('\n');
            // 逐项列出提供的能力
            foreach (var provided in node.Manifest.Provides)
            {
                builder.Append("  provides ").Append(provided);
                // 能力由别的清单提供，本节点的这一项没有被选中
                if (!node.IsSelectedFor(provided.Id))
                {
                    builder.Append(" (not selected)");
                }

                builder.Append('\n');
            }

            // 依赖的去向从节点边里反查：找不到匹配的依赖节点只可能是缺失的可选依赖，必需依赖缺失在求解时就已失败
            foreach (var requirement in node.Manifest.Requires)
            {
                builder.Append("  requires ").Append(requirement).Append(" -> ");
                var dependency = node.Dependencies.FirstOrDefault(d => d.Manifest.Provides.Any(requirement.IsSatisfiedBy));
                builder.Append(dependency is null ? "(missing, optional)" : dependency.Manifest.Id).Append('\n');
            }
        }

        return builder.ToString();
    }
}
