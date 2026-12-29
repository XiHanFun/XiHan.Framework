// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Security.Abstractions.Permissions;

/// <summary>
/// RBAC 检查器
/// </summary>
/// <remarks>
/// 用户本身的授予与其角色（来自 <see cref="SecurityOptions.RoleClaim"/> 声明）的授予之并集，存储都没命中时再并上各 <see cref="IPermissionGrantSource"/> 的额外授予；<see cref="PermissionGrant.All"/> 匹配任何权限。授予命中之后再经全部 <see cref="IPermissionFilter"/> 收窄（逐个 AND，任一拒绝即不持有）；匿名主体与授予未命中时不调用过滤器。存储、来源或过滤器返回的失败原样返回，不当作不持有（RFC-0008，ADR-0071）
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class PermissionChecker : IPermissionChecker
{
    /// <summary>
    /// 授予存储
    /// </summary>
    /// <remarks>
    /// 每次判定按主体与租户查询
    /// </remarks>
    private readonly IPermissionGrantStore _store;

    /// <summary>
    /// 安全选项
    /// </summary>
    /// <remarks>
    /// 提供承载角色的声明类型
    /// </remarks>
    private readonly SecurityOptions _options;

    /// <summary>
    /// 收窄过滤器，按登记顺序
    /// </summary>
    /// <remarks>
    /// 没有登记时为空
    /// </remarks>
    private readonly IPermissionFilter[] _filters;

    /// <summary>
    /// 存储之外的授予来源，按登记顺序
    /// </summary>
    /// <remarks>
    /// 没有登记时为空
    /// </remarks>
    private readonly IPermissionGrantSource[] _sources;

    /// <summary>
    /// 创建检查器
    /// </summary>
    /// <remarks>
    /// 容器解析时 <c>filters</c> 与 <c>sources</c> 是全部登记的 <see cref="IPermissionFilter"/> 与 <see cref="IPermissionGrantSource"/>（没有就是空集合）
    /// <c>filters</c> 取 <c>null</c>、<c>sources</c> 取 <c>null</c>
    /// </remarks>
    /// <param name="store">授予存储</param>
    /// <param name="options">安全选项</param>
    public PermissionChecker(IPermissionGrantStore store, SecurityOptions options)
        : this(store, options, null, null)
    {
    }

    /// <summary>
    /// 创建检查器
    /// </summary>
    /// <remarks>
    /// 容器解析时 <c>filters</c> 与 <c>sources</c> 是全部登记的 <see cref="IPermissionFilter"/> 与 <see cref="IPermissionGrantSource"/>（没有就是空集合）
    /// <c>sources</c> 取 <c>null</c>
    /// </remarks>
    /// <param name="store">授予存储</param>
    /// <param name="options">安全选项</param>
    /// <param name="filters">授予命中之后的收窄过滤器；<see langword="null"/> 视为没有</param>
    public PermissionChecker(IPermissionGrantStore store, SecurityOptions options, IEnumerable<IPermissionFilter>? filters)
        : this(store, options, filters, null)
    {
    }

    /// <summary>
    /// 创建检查器
    /// </summary>
    /// <remarks>
    /// 容器解析时 <paramref name="filters"/> 与 <paramref name="sources"/> 是全部登记的 <see cref="IPermissionFilter"/> 与 <see cref="IPermissionGrantSource"/>（没有就是空集合）
    /// </remarks>
    /// <param name="store">授予存储</param>
    /// <param name="options">安全选项</param>
    /// <param name="filters">授予命中之后的收窄过滤器；<see langword="null"/> 视为没有</param>
    /// <param name="sources">存储之外的授予来源；<see langword="null"/> 视为没有</param>
    public PermissionChecker(IPermissionGrantStore store, SecurityOptions options, IEnumerable<IPermissionFilter>? filters, IEnumerable<IPermissionGrantSource>? sources)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _filters = filters is null ? [] : [.. filters];
        if (Array.Exists(_filters, static f => f is null))
        {
            throw new ArgumentException("Permission filters must not contain null.", nameof(filters));
        }

        _sources = sources is null ? [] : [.. sources];
        if (Array.Exists(_sources, static s => s is null))
        {
            throw new ArgumentException("Permission grant sources must not contain null.", nameof(sources));
        }
    }

    /// <inheritdoc />
    public async ValueTask<Result<bool>> HasPermissionAsync(SecurityContext security, string permission, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(security);
        ArgumentException.ThrowIfNullOrWhiteSpace(permission);
        // 匿名主体没有任何权限，也不访问存储、不调用过滤器
        if (!security.Principal.IsAuthenticated)
        {
            return false;
        }

        // 授予读不到是失败而不是"没有授予"：原样返回，调用以 503 结束，不能落到 403
        var granted = await IsGrantedAsync(security, security.Principal.Id, permission, cancellationToken).ConfigureAwait(false);
        if (granted.IsFailure || !granted.ValueOrThrow())
        {
            return granted;
        }

        // 授予命中之后才收窄：过滤器只能拿走权限、不能凭空给出；全部放行才算持有
        // 过滤器无法判定时同样原样返回失败——跳过它等于放行，按拒绝处理又会把故障变成 403
        foreach (var filter in _filters)
        {
            var allowed = await filter.AllowsAsync(security, permission, cancellationToken).ConfigureAwait(false);
            // 这个过滤器拦下或判定不了：不再问后面的
            if (allowed.IsFailure || !allowed.ValueOrThrow())
            {
                return allowed;
            }
        }

        return true;
    }

    /// <summary>
    /// 授予是否命中
    /// </summary>
    /// <remarks>
    /// 用户与它的全部角色一次读出（批量优先），存储没命中时再逐个查授予来源；来源任一命中即返回，避免多余的访问。读取失败立即返回该失败，不当作不持有
    /// </remarks>
    /// <param name="security">当前调用的主体与租户</param>
    /// <param name="principalId">主体 ID</param>
    /// <param name="permission">权限码</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>授予命中为真；授予读不到时为对应的错误</returns>
    private async ValueTask<Result<bool>> IsGrantedAsync(SecurityContext security, string principalId, string permission, CancellationToken cancellationToken)
    {
        // 第一步：把用户自己与它的每个角色都当作授予主体；空白的角色声明不是角色，身份提供方写了也不理会
        List<GrantSubject> subjects = [GrantSubject.ForUser(principalId)];
        subjects.AddRange(security.Principal.ClaimValues(_options.RoleClaim).Where(static role => !string.IsNullOrWhiteSpace(role)).Select(GrantSubject.ForRole));
        var stored = await _store.GetManyAsync(subjects, security.Tenant?.Id, cancellationToken).ConfigureAwait(false);
        // 授予存储读不到：原样返回失败
        if (!stored.TryGetValue(out var grants))
        {
            return stored.Error!;
        }

        // 任一主体的授予命中即可
        if (grants.Any(granted => Matches(granted, permission)))
        {
            return true;
        }

        // 第二步：存储没命中，再逐个问其他授予来源
        // 存储之外的授予（角色继承、委托等）只能加：命中后与存储授予一样经全部过滤器收窄
        foreach (var source in _sources)
        {
            var granted = await source.GetGrantsAsync(security, cancellationToken).ConfigureAwait(false);
            // 读取失败原样返回，命中返回真；都不是才问下一个来源
            if (granted.IsFailure || Matches(granted.ValueOrThrow(), permission))
            {
                return granted.Map(static _ => true);
            }
        }

        return false;
    }

    /// <summary>
    /// 授予集合是否命中：通配 <see cref="PermissionGrant.All"/> 或与权限码精确相等（区分大小写）
    /// </summary>
    /// <param name="grants">一个主体或来源的权限码集合</param>
    /// <param name="permission">要判定的权限码</param>
    /// <returns>命中为真</returns>
    private static bool Matches(IReadOnlyCollection<string> grants, string permission)
    {
        // 通配授予命中任何权限码
        foreach (var grant in grants)
        {
            if (string.Equals(grant, PermissionGrant.All, StringComparison.Ordinal) || string.Equals(grant, permission, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
