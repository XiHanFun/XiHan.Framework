// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions.Permissions;

namespace XiHan.Framework.Security.Abstractions.Authorization;

/// <summary>
/// 策略目录
/// </summary>
/// <remarks>
/// 注册的 <see cref="IPolicy"/> 按名查找；<c>permission:&lt;code&gt;</c> 在权限已登记于 <see cref="PermissionRegistry"/> 时动态创建权限策略。授权能力在宿主的启动核对里经 <see cref="EnforceOn"/> 核对操作契约按名引用的策略（ADR-0080、ADR-0085）
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class PolicyCatalog
{
    /// <summary>
    /// 显式注册的策略，按名索引（区分大小写）
    /// </summary>
    private readonly Dictionary<string, IPolicy> _policies = new(StringComparer.Ordinal);

    /// <summary>
    /// 权限登记表
    /// </summary>
    /// <remarks>
    /// 只为已登记的权限码动态创建权限策略
    /// </remarks>
    private readonly PermissionRegistry _permissions;

    /// <summary>
    /// 动态创建的权限策略所用的检查器
    /// </summary>
    private readonly IPermissionChecker _checker;

    /// <summary>
    /// 创建目录
    /// </summary>
    /// <remarks>
    /// 策略名重复抛出 <see cref="ArgumentException"/>
    /// </remarks>
    /// <param name="policies">应用注册的策略</param>
    /// <param name="permissions">权限登记表</param>
    /// <param name="checker">权限检查器，交给动态创建的权限策略</param>
    public PolicyCatalog(IEnumerable<IPolicy> policies, PermissionRegistry permissions, IPermissionChecker checker)
    {
        ArgumentNullException.ThrowIfNull(policies);
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _checker = checker ?? throw new ArgumentNullException(nameof(checker));
        // 按名建索引，重名说明两处注册冲突，直接失败
        foreach (var policy in policies)
        {
            if (!_policies.TryAdd(policy.Name, policy))
            {
                throw new ArgumentException($"Policy name '{policy.Name}' is duplicated.", nameof(policies));
            }
        }
    }

    /// <summary>
    /// 已注册的策略名
    /// </summary>
    public IReadOnlyCollection<string> Names => _policies.Keys;

    /// <summary>
    /// 按名查找
    /// </summary>
    /// <param name="name">策略名，区分大小写</param>
    /// <returns>对应的策略；没有时无值</returns>
    public Maybe<IPolicy> Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        // 先找显式注册的：应用可以用同名策略替换权限策略的判定
        if (_policies.TryGetValue(name, out var policy))
        {
            return Maybe.Some(policy);
        }

        // 注册表里没有再看是否为权限策略：只为已登记的权限码动态创建，未登记的权限码视为策略不存在
        var code = PermissionPolicy.CodeOf(name);
        return code is not null && _permissions.Find(code).HasValue
            ? Maybe.Some<IPolicy>(new PermissionPolicy(code, _checker))
            : default;
    }

    /// <summary>
    /// 核对操作契约按名引用的策略都在目录里，并让此后登记的操作逐个经过同一核对
    /// </summary>
    /// <remarks>
    /// 由 <c>security.authorization@1</c> 的 Provider 在 <c>Configure</c> 里经 <c>FeatureContext.AddStartupCheck</c> 登记为启动核对（ADR-0080、ADR-0085）：内核在容器建好之后、任何特性启动之前执行它，不论失败策略，抛出即终止启动。策略是容器里的 <see cref="IPolicy"/>，容器建好才知道全部策略名；配置阶段登记的操作（含配置阶段发现的插件的代理操作）此时都已在登记表里。契约的权限码已在装配完成时由内核核对，这里只看 <see cref="OperationContract.Policy"/>（<c>permission:&lt;code&gt;</c> 形式的策略名同样要求权限码已登记）。有不存在的策略时抛出携带 <see cref="SecurityErrors.UnregisteredPolicy"/> 的 <see cref="FrameworkException"/>，一次列出全部；此后登记的操作（插件握手之后）引用了不存在的策略，登记时返回同一错误码，整组不登记
    /// </remarks>
    /// <param name="operations">操作登记表</param>
    public void EnforceOn(OperationRegistry operations)
    {
        ArgumentNullException.ThrowIfNull(operations);
        // 核对已登记的操作，并留下同一个核对函数给以后登记的操作用
        var failing = operations.Enforce(UnregisteredPolicyOf);
        // 有操作引用了不存在的策略：一次列出全部，终止启动
        if (failing.Count > 0)
        {
            var violations = failing.Select(static d => $"'{d.Id}' of '{d.OwnerId}' requires policy '{d.Contract.Policy}'");
            throw new FrameworkException(SecurityErrors.UnregisteredPolicy, $"Operations reference policies that do not exist: {string.Join("; ", violations)}. Register each policy as an 'IPolicy' service; a 'permission:<code>' policy needs the code registered with 'FeatureContext.AddPermission'.");
        }
    }

    /// <summary>
    /// 操作契约引用的策略不存在时的错误
    /// </summary>
    /// <remarks>
    /// 没有策略要求或策略存在时为 <see langword="null"/>
    /// </remarks>
    /// <param name="descriptor">操作描述符</param>
    /// <returns>策略不存在时的错误；没有问题时为 <see langword="null"/></returns>
    private Error? UnregisteredPolicyOf(OperationDescriptor descriptor)
        => descriptor.Contract.Policy is { } policy && !Find(policy).HasValue
            ? Error.Validation(SecurityErrors.UnregisteredPolicy, SecurityMessages.OperationPolicyUnregistered, MessageArguments.Of(("id", descriptor.Id), ("owner", descriptor.OwnerId), ("policy", policy)))
            : null;
}
