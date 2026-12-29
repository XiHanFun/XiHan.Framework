// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using Microsoft.Extensions.Configuration;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Kernel.Hosting;

/// <summary>
/// 本节点承担的角色
/// </summary>
/// <remarks>
/// <para>节点在配置 <c>XiHan:Hosting:Roles</c> 里以列表声明自己的角色（如 <c>["http", "worker"]</c>）；没有配置就是全部角色（<see cref="IsAll"/>），与不分角色时的行为完全相同（RFC-0002「节点角色」，ADR-0370）。</para>
/// <para>框架认识两个角色：<see cref="Http"/> 的节点映射协议适配器的端点，<see cref="Worker"/> 的节点消费消息、运行调度引擎。别的角色名由应用自己定义，框架不认识也不报错。清单声明了 <c>nodeRoles</c> 的特性只在角色相交的节点上启动（<see cref="Admits"/>），其余节点照常装配、不启动。</para>
/// <para>构建应用时读一次，之后不变：容器里登记为单例，特性在装配时经 <see cref="FeatureContext.NodeRoles"/> 取到同一个值，应用在 <c>AddXiHan</c> 之前用 <see cref="FromConfiguration"/> 读同一份配置，据此决定是否登记自己的宿主服务。</para>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class NodeRoles
{
    /// <summary>
    /// 配置节
    /// </summary>
    /// <remarks>
    /// 角色列表在它下面的 <c>Roles</c>
    /// </remarks>
    public const string ConfigurationSection = "XiHan:Hosting";

    /// <summary>
    /// 映射协议适配器端点的角色
    /// </summary>
    /// <remarks>
    /// 没有它的节点上，HTTP、gRPC、MCP、CloudEvents 入站与对象存储签名地址的 <c>MapXiHan*</c> 不映射端点；健康探针总是映射
    /// </remarks>
    public const string Http = "http";

    /// <summary>
    /// 做后台处理的角色
    /// </summary>
    /// <remarks>
    /// 没有它的节点上，消息运行时不把订阅交给代理（不消费消息、发布照常），调度引擎不轮询（不参与选主、不运行作业）
    /// </remarks>
    public const string Worker = "worker";

    /// <summary>
    /// 角色列表在配置节下的键
    /// </summary>
    private const string RolesKey = "Roles";

    /// <summary>
    /// 声明的角色，按声明顺序
    /// </summary>
    /// <remarks>
    /// 为 <see langword="null"/> 表示没有配置、承担全部角色
    /// </remarks>
    private readonly string[]? _roles;

    /// <summary>
    /// 创建角色集合
    /// </summary>
    /// <param name="roles">已核对过的角色；<see langword="null"/> 表示全部角色</param>
    private NodeRoles(string[]? roles) => _roles = roles;

    /// <summary>
    /// 承担全部角色的节点
    /// </summary>
    /// <remarks>
    /// 没有配置时的值：每个特性都启动，<see cref="Has"/> 对任何角色都为真
    /// </remarks>
    public static NodeRoles All { get; } = new(null);

    /// <summary>
    /// 是否承担全部角色（没有配置）
    /// </summary>
    public bool IsAll => _roles is null;

    /// <summary>
    /// 声明的角色，按声明顺序
    /// </summary>
    /// <remarks>
    /// 承担全部角色时为空，以 <see cref="IsAll"/> 区分
    /// </remarks>
    public IReadOnlyList<string> Roles => _roles ?? [];

    /// <summary>
    /// 只承担给定角色的节点
    /// </summary>
    /// <param name="roles">至少一项，每一项合 <see cref="NodeRoleName"/> 的文法、不重复</param>
    /// <returns>只承担这些角色的节点</returns>
    /// <exception cref="ArgumentException">为空、有不合文法或重复的项</exception>
    public static NodeRoles Of(params IReadOnlyList<string> roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        if (roles.Count == 0)
        {
            throw new ArgumentException("At least one node role is required; use 'NodeRoles.All' for a node that takes every role.", nameof(roles));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        // 逐项核对文法与重复，任一不合即抛出
        foreach (var role in roles)
        {
            if (!NodeRoleName.IsValid(role))
            {
                throw new ArgumentException($"Node role '{role}' must start with a lowercase letter, contain only lowercase letters, digits and hyphens, and be at most {NodeRoleName.MaxLength.ToString(CultureInfo.InvariantCulture)} characters long.", nameof(roles));
            }

            if (!seen.Add(role))
            {
                throw new ArgumentException($"Node role '{role}' is listed more than once.", nameof(roles));
            }
        }

        return new NodeRoles([.. roles]);
    }

    /// <summary>
    /// 从配置读取
    /// </summary>
    /// <remarks>
    /// 读 <c>XiHan:Hosting:Roles</c>：没有这一节（含 JSON 里写成空数组）是全部角色；否则必须是列表（键是下标，环境变量写成 <c>XiHan__Hosting__Roles__0</c>），每一项是合文法的角色名、不重复，按下标顺序
    /// </remarks>
    /// <param name="configuration">宿主配置，从根开始</param>
    /// <returns>本节点的角色；没有配置时为 <c>All</c></returns>
    /// <exception cref="FrameworkException">配置不合法（<see cref="KernelErrors.InvalidNodeRoles"/>），消息写明配置键与原值</exception>
    public static NodeRoles FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(ConfigurationSection).GetSection(RolesKey);
        var items = section.GetChildren().ToList();
        // 写成单个值（如环境变量 XiHan__Hosting__Roles=http,worker）不按逗号拆：列表只有一种写法，写错在启动时报出，不猜
        if (section.Value is { } single)
        {
            throw Invalid($"'{section.Path}' must be a list of node roles such as ['http', 'worker'], with each role as its own item ('{section.Path}:0', '{section.Path}:1', ...), but was the single value '{single}'.");
        }

        // 没有配置角色：承担全部角色，与不分角色时一样
        if (items.Count == 0)
        {
            return All;
        }

        var roles = new string[items.Count];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        // 逐项核对：键是下标、值是文本、合角色名文法、不重复
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            // 列表的键是下标；别的键说明写成了对象，同样不是列表
            if (!int.TryParse(item.Key, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                throw Invalid($"'{section.Path}' must be a list of node roles, but has the key '{item.Key}'.");
            }

            // 这一项下面还有子键：不是角色名
            if (item.Value is not { } role)
            {
                throw Invalid($"'{item.Path}' must be a node role name, but is a section.");
            }

            // 角色名不合文法：大小写或字符写错，不猜测本意
            if (!NodeRoleName.IsValid(role))
            {
                throw Invalid($"'{item.Path}' must be a node role name that starts with a lowercase letter, contains only lowercase letters, digits and hyphens, and is at most {NodeRoleName.MaxLength.ToString(CultureInfo.InvariantCulture)} characters long, but was '{role}'.");
            }

            // 同一角色写了两遍：多半是合并配置时出错
            if (!seen.Add(role))
            {
                throw Invalid($"'{item.Path}' repeats the node role '{role}'.");
            }

            roles[index] = role;
        }

        return new NodeRoles(roles);
    }

    /// <summary>
    /// 本节点是否承担该角色
    /// </summary>
    /// <remarks>
    /// 承担全部角色时总为真；按序数比较，角色名区分大小写
    /// </remarks>
    /// <param name="role">角色名，区分大小写</param>
    /// <returns>承担该角色为真</returns>
    public bool Has(string role)
    {
        ArgumentNullException.ThrowIfNull(role);
        return _roles is null || Array.IndexOf(_roles, role) >= 0;
    }

    /// <summary>
    /// 清单声明的特性是否在本节点上启动
    /// </summary>
    /// <remarks>
    /// 清单没有声明 <c>nodeRoles</c>、本节点承担全部角色，或两者至少有一个相同的角色时为真
    /// </remarks>
    /// <param name="manifest">特性的清单</param>
    /// <returns>应在本节点启动为真；为假时特性照常装配、只是休眠</returns>
    public bool Admits(Manifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return _roles is null || manifest.NodeRoles.Count == 0 || manifest.NodeRoles.Any(Has);
    }

    /// <inheritdoc />
    /// <remarks>
    /// 承担全部角色时为 <c>*</c>，否则是以逗号与空格连接的角色名
    /// </remarks>
    public override string ToString() => _roles is null ? "*" : string.Join(", ", _roles);

    /// <summary>
    /// 节点角色配置不合法的异常
    /// </summary>
    /// <param name="message">写明配置键与原值的说明</param>
    /// <returns>带错误码的异常，由调用方抛出</returns>
    private static FrameworkException Invalid(string message) => new(KernelErrors.InvalidNodeRoles, message);
}
