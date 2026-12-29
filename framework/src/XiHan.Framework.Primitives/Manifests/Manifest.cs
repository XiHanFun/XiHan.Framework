// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.RegularExpressions;

namespace XiHan.Framework.Primitives.Manifests;

/// <summary>
/// <c>xihan.manifest.json</c> 的对象模型，与 <c>spec/manifest/manifest.schema.json</c> 一一对应
/// </summary>
/// <remarks>
/// 只做数据与格式校验；收集、解析与求解是内核的职责
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed partial record Manifest
{
    /// <summary>
    /// 清单 ID：<c>xihan.&lt;领域&gt;.&lt;名称&gt;</c>
    /// </summary>
    public required string Id
    {
        get => field;
        init => field = ManifestId.Validate(value);
    }

    /// <summary>
    /// 所属包 ID
    /// </summary>
    public string? Package { get; init; }

    /// <summary>
    /// 包版本（SemVer 2.0）
    /// </summary>
    public required string Version
    {
        get => field;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = SemVerPattern().IsMatch(value)
                ? value
                : throw new ArgumentException($"Version '{value}' is not a valid SemVer string.", nameof(value));
        }
    }

    /// <summary>
    /// 依赖的原语层大版本
    /// </summary>
    public required int Primitives
    {
        get => field;
        init => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The primitives major version must be a positive integer.");
    }

    /// <summary>
    /// 稳定性
    /// </summary>
    public required Stability Stability { get; init; }

    /// <summary>
    /// 种类
    /// </summary>
    public required ManifestKind Kind { get; init; }

    /// <summary>
    /// 在能力解析中的角色
    /// </summary>
    public ManifestRole Role { get; init; } = ManifestRole.Provider;

    /// <summary>
    /// 插件隔离边界
    /// </summary>
    /// <remarks>
    /// 仅 <see cref="ManifestKind.Plugin"/> 需要
    /// </remarks>
    public PluginIsolation? Isolation { get; init; }

    /// <summary>
    /// 提供的能力
    /// </summary>
    public IReadOnlyList<CapabilityDeclaration> Provides { get; init; } = [];

    /// <summary>
    /// 依赖的能力
    /// </summary>
    public IReadOnlyList<CapabilityRequirement> Requires { get; init; } = [];

    /// <summary>
    /// 需要宿主注入的资源
    /// </summary>
    public IReadOnlyList<Binding> Bindings { get; init; } = [];

    /// <summary>
    /// 贡献点
    /// </summary>
    public Contributions Contributes { get; init; } = Contributions.Empty;

    /// <summary>
    /// 激活事件
    /// </summary>
    /// <remarks>
    /// 默认 <c>onStartup</c>；每一项的文法见 <see cref="ActivationEvent"/>
    /// </remarks>
    public IReadOnlyList<string> Activation
    {
        get => field;
        init => field = ValidateAll(value, ActivationEvent.IsValid, "Activation event");
    } = ["onStartup"];

    /// <summary>
    /// 特性需要的节点角色
    /// </summary>
    /// <remarks>
    /// 空表示不限（缺省），在每个节点上启动；非空时只在本节点角色与它相交的节点上启动，其余节点照常装配、不启动（RFC-0002「节点角色」，ADR-0370）。每一项合 <see cref="NodeRoleName"/> 的文法、不重复；插件清单不得声明（<see cref="Validate"/>）
    /// </remarks>
    /// <exception cref="ArgumentException">有不合文法或重复的项</exception>
    [ApiLevel(Stability.Preview, "5.0")]
    public IReadOnlyList<string> NodeRoles
    {
        get => field;
        init => field = ValidateNodeRoles(value);
    } = [];

    /// <summary>
    /// 插件所需权限
    /// </summary>
    /// <remarks>
    /// 由宿主配置授予
    /// </remarks>
    public IReadOnlyList<string> Permissions
    {
        get => field;
        init => field = ValidateAll(value, static permission => PermissionPattern().IsMatch(permission), "Permission");
    } = [];

    /// <summary>
    /// 入口类型的完全限定名
    /// </summary>
    public string? Entry { get; init; }

    /// <summary>
    /// 检查跨字段约束
    /// </summary>
    /// <remarks>
    /// 插件必须声明隔离边界；非插件不得声明隔离边界或权限；同一能力不得重复提供或重复依赖；绑定名不得重复；插件不得声明节点角色
    /// </remarks>
    /// <returns>满足全部约束时成功；否则是第一条不满足的约束</returns>
    public Result Validate()
    {
        // 单字段格式在 init 访问器里已经拦截，这里只做字段之间的组合约束
        if (Kind == ManifestKind.Plugin && Isolation is null)
        {
            return Error.Validation(ErrorCode.InvalidArgument, ManifestMessages.IsolationRequired, MessageArguments.Of(("id", Id)));
        }

        // 不是插件却写了隔离边界或权限：这两项只对插件有意义
        if (Kind != ManifestKind.Plugin && (Isolation is not null || Permissions.Count > 0))
        {
            return Error.Validation(ErrorCode.InvalidArgument, ManifestMessages.IsolationNotAllowed, MessageArguments.Of(("id", Id)));
        }

        // 同一种能力、依赖或绑定名写了两次，装配时分不清该用哪一条
        if (HasDuplicates(Provides.Select(static p => p.Id)))
        {
            return Error.Validation(ErrorCode.InvalidArgument, ManifestMessages.DuplicateProvides, MessageArguments.Of(("id", Id)));
        }

        if (HasDuplicates(Requires.Select(static r => r.Id)))
        {
            return Error.Validation(ErrorCode.InvalidArgument, ManifestMessages.DuplicateRequires, MessageArguments.Of(("id", Id)));
        }

        if (HasDuplicates(Bindings.Select(static b => b.Name)))
        {
            return Error.Validation(ErrorCode.InvalidArgument, ManifestMessages.DuplicateBindings, MessageArguments.Of(("id", Id)));
        }

        // 插件在哪个节点上加载由插件宿主决定，插件清单不声明节点角色；排在已有约束之后，以前的清单报出的错误不变
        if (Kind == ManifestKind.Plugin && NodeRoles.Count > 0)
        {
            return Error.Validation(ErrorCode.InvalidArgument, ManifestMessages.NodeRolesNotAllowed, MessageArguments.Of(("id", Id)));
        }

        return Result.Success();
    }

    /// <summary>
    /// 校验节点角色：每一项合文法、不重复
    /// </summary>
    /// <remarks>
    /// 通过时原样返回列表
    /// </remarks>
    /// <param name="values">节点角色</param>
    /// <returns>原样的列表</returns>
    private static IReadOnlyList<string> ValidateNodeRoles(IReadOnlyList<string> values)
    {
        ValidateAll(values, NodeRoleName.IsValid, "Node role");
        if (HasDuplicates(values))
        {
            throw new ArgumentException("Node roles must not repeat.", nameof(values));
        }

        return values;
    }

    /// <summary>
    /// 校验列表中每一项都通过 <paramref name="accepts"/>
    /// </summary>
    /// <remarks>
    /// 通过时原样返回列表
    /// </remarks>
    /// <param name="values">待校验的值</param>
    /// <param name="accepts">每一项必须通过的判定</param>
    /// <param name="what">出错时用于描述该项的名词，例如 <c>Activation event</c></param>
    /// <returns>原样的列表</returns>
    private static IReadOnlyList<string> ValidateAll(IReadOnlyList<string> values, Func<string, bool> accepts, string what)
    {
        ArgumentNullException.ThrowIfNull(values);
        // 逐项核对，有一项不合格就整个拒绝
        foreach (var value in values)
        {
            if (value is null || !accepts(value))
            {
                throw new ArgumentException($"{what} '{value}' is not well-formed.", nameof(values));
            }
        }

        return values;
    }

    /// <summary>
    /// 序列中是否有重复项（序号比较）
    /// </summary>
    /// <param name="values">要检查的文本</param>
    /// <returns>有重复项时为真</returns>
    private static bool HasDuplicates(IEnumerable<string> values)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values)
        {
            // 加不进集合说明前面已经出现过
            if (!seen.Add(value))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// SemVer 2.0 版本号的正则：三段数字，可选预发布与构建元数据
    /// </summary>
    /// <returns>源生成的正则</returns>
    [GeneratedRegex("^[0-9]+\\.[0-9]+\\.[0-9]+(-[0-9A-Za-z.-]+)?(\\+[0-9A-Za-z.-]+)?\\z")]
    private static partial Regex SemVerPattern();

    /// <summary>
    /// 插件权限的正则：<c>net.outbound</c>、<c>fs.read</c>、<c>fs.write</c> 或 <c>capability</c> 前缀加冒号与目标
    /// </summary>
    /// <returns>源生成的正则</returns>
    [GeneratedRegex("^(net\\.outbound|fs\\.read|fs\\.write|capability):.+\\z")]
    private static partial Regex PermissionPattern();
}
