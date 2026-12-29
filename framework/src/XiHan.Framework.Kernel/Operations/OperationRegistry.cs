// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Concurrent;
using Microsoft.Extensions.Primitives;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Operations;

/// <summary>
/// 应用内全部操作的登记表
/// </summary>
/// <remarks>
/// 操作 ID 唯一，容量有界。特性在配置阶段经 <c>FeatureContext.AddOperation</c> 登记，协议适配器按它发布端点。登记表在构造时绑定它核对的 <see cref="PermissionRegistry"/>：操作引用的权限码必须已登记，装配完成时由 <c>AppBuilder.Build</c> 一次核对（未登记即启动失败），此后登记的操作（插件握手之后）由 <see cref="AddRange"/> 在登记时核对。插件宿主卸载插件时经 <see cref="RemoveOwnedBy"/> 按归属撤回它登记的操作与权限码，之后可以再登记（ADR-0085）
/// 内容每变一次，<see cref="GetChangeToken"/> 给出的令牌触发一次，协议适配器据此让发布的端点、文档与 tool 表跟随登记表（ADR-0251）
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class OperationRegistry
{
    /// <summary>
    /// 默认容量
    /// </summary>
    public const int DefaultCapacity = 10_000;

    /// <summary>
    /// 操作 ID → 描述
    /// </summary>
    private readonly ConcurrentDictionary<string, OperationDescriptor> _operations = new(StringComparer.Ordinal);

    /// <summary>
    /// 容量上限
    /// </summary>
    private readonly int _capacity;

    /// <summary>
    /// 核对操作引用的权限码、并随一组操作登记归属定义的权限码的权限登记表
    /// </summary>
    private readonly PermissionRegistry _permissions;

    /// <summary>
    /// 每次登记的每一项都要经过的核对
    /// </summary>
    /// <remarks>
    /// 装配阶段为空（定义权限码的特性可能按拓扑排在后面，此时核对会误报）；装配完成时挂上权限码核对，授权能力启动时挂上策略名核对（<see cref="Enforce"/>）。只在 <see cref="_gate"/> 内读写
    /// </remarks>
    private readonly List<Func<OperationDescriptor, Error?>> _checks = [];

    /// <summary>
    /// 每次登记的整组都要经过的核对
    /// </summary>
    /// <remarks>
    /// 参数依次是当时已登记的与这一组新增的；挂上之前已登记的在挂上时核对（<see cref="EnforceAdditions"/>）。只在 <see cref="_gate"/> 内读写
    /// </remarks>
    private readonly List<Func<IReadOnlyList<OperationDescriptor>, IReadOnlyList<OperationDescriptor>, Error?>> _additionChecks = [];

    /// <summary>
    /// 登记的互斥锁
    /// </summary>
    /// <remarks>
    /// 只串行化写入（整组校验与插入、挂核对、换变更令牌）；读取走并发字典，不取锁
    /// </remarks>
    private readonly Lock _gate = new();

    /// <summary>
    /// 当前这一代的变更令牌
    /// </summary>
    /// <remarks>
    /// 内容变了就在 <see cref="_gate"/> 内换上新的，旧的在锁外触发：订阅者在回调里重新取令牌时拿到的已是新的，回调里再登记也不会死锁
    /// </remarks>
    private RegistryChangeToken _changes = new();

    /// <summary>
    /// 创建登记表
    /// </summary>
    /// <remarks>
    /// <c>capacity</c> 取 <c>DefaultCapacity</c>
    /// </remarks>
    /// <param name="permissions">核对操作引用的权限码、登记一组操作的归属定义的权限码所用的权限登记表</param>
    public OperationRegistry(PermissionRegistry permissions)
        : this(permissions, DefaultCapacity)
    {
    }

    /// <summary>
    /// 创建登记表
    /// </summary>
    /// <param name="permissions">核对操作引用的权限码、登记一组操作的归属定义的权限码所用的权限登记表</param>
    /// <param name="capacity">容量上限，至少 1</param>
    public OperationRegistry(PermissionRegistry permissions, int capacity)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _permissions = permissions;
        _capacity = capacity;
    }

    /// <summary>
    /// 已登记的数量
    /// </summary>
    public int Count => _operations.Count;

    /// <summary>
    /// 登记操作
    /// </summary>
    /// <remarks>
    /// 是 <see cref="AddRange"/> 只有一个操作、没有权限码、归属取 <see cref="OperationDescriptor.OwnerId"/> 的特例：重复 ID 返回 <see cref="KernelErrors.DuplicateOperation"/>；装配完成之后登记、引用了未登记权限码的返回 <see cref="KernelErrors.UnregisteredPermission"/>；超限返回 <see cref="KernelErrors.OperationRegistryFull"/>
    /// </remarks>
    /// <param name="descriptor">操作描述符</param>
    /// <returns>成功，或说明哪一项不过的错误</returns>
    public Result Add(OperationDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return AddRange(descriptor.OwnerId, [descriptor], []);
    }

    /// <summary>
    /// 一次登记一个归属的一组操作连同它定义的权限码，全部登记或一个都不登记
    /// </summary>
    /// <remarks>
    /// 插件握手声明的操作与清单声明的权限码经它登记（ADR-0080），归属是插件的清单 ID，卸载时经 <see cref="RemoveOwnedBy"/> 一起撤回（ADR-0085）。权限码先进权限登记表，同组的操作可以引用它们；任一项不过——操作与已登记的或同一批里的重复（<see cref="KernelErrors.DuplicateOperation"/>）、整批超出容量（<see cref="KernelErrors.OperationRegistryFull"/>）、权限码与已登记的重复或超出容量（<see cref="KernelErrors.DuplicatePermission"/> / <see cref="KernelErrors.PermissionRegistryFull"/>）、装配完成之后引用了未登记的权限码（<see cref="KernelErrors.UnregisteredPermission"/>）、经 <see cref="Enforce"/> 或 <see cref="EnforceAdditions"/> 挂上的核对不通过（返回核对给出的错误）——都返回第一项的失败，已写进的权限码撤回，两个登记表都不变，不会留下被拒插件的半组登记。都为空返回成功；集合里有 <see langword="null"/>、或操作的 <see cref="OperationDescriptor.OwnerId"/> 不是 <paramref name="ownerId"/>，抛出 <see cref="ArgumentException"/>
    /// 写入了操作或权限码时，在锁外触发 <see cref="GetChangeToken"/> 的令牌，订阅者的回调在返回之前执行完；回调抛出的异常在登记完成之后原样抛给调用方
    /// </remarks>
    /// <param name="ownerId">归属：特性或插件的清单 ID；每个操作的 <see cref="OperationDescriptor.OwnerId"/> 都必须是它，权限码按它记下归属</param>
    /// <param name="descriptors">操作</param>
    /// <param name="permissions">这个归属定义的权限码；没有时传空集合</param>
    /// <returns>全部登记时为成功；任一项不过时为第一项的错误，两个登记表都不变</returns>
    public Result AddRange(string ownerId, IReadOnlyList<OperationDescriptor> descriptors, IReadOnlyList<PermissionDefinition> permissions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        ArgumentNullException.ThrowIfNull(descriptors);
        ArgumentNullException.ThrowIfNull(permissions);
        if (descriptors.Any(static d => d is null))
        {
            throw new ArgumentException("Operation descriptors must not contain null.", nameof(descriptors));
        }

        // 一组只有一个归属：撤回按归属进行，混进别的归属的操作会被错撤或漏撤
        if (descriptors.FirstOrDefault(d => !string.Equals(d.OwnerId, ownerId, StringComparison.Ordinal)) is { } foreign)
        {
            throw new ArgumentException($"Operation '{foreign.Id}' is owned by '{foreign.OwnerId}', not by '{ownerId}'; register each owner's operations separately.", nameof(descriptors));
        }

        // 校验与写入在同一个锁里：整组要么全进、要么不进，并发登记看不到半组
        // 登记只发生在配置阶段与插件加载时，读取（Find / All）不取锁
        RegistryChangeToken? changed;
        lock (_gate)
        {
            var batch = new Dictionary<string, OperationDescriptor>(StringComparer.Ordinal);
            // 第一步：操作 ID 不能与已登记的重复，同一批里也不能重复
            foreach (var descriptor in descriptors)
            {
                // 重复：错误里带上先登记的一方，便于定位冲突
                if (_operations.TryGetValue(descriptor.Id, out var existing) || batch.TryGetValue(descriptor.Id, out existing))
                {
                    return new Error(KernelErrors.DuplicateOperation, KernelMessages.DuplicateOperation, MessageArguments.Of(("id", descriptor.Id), ("owner", existing.OwnerId)));
                }

                batch.Add(descriptor.Id, descriptor);
            }

            // 第二步：整批放不下就全部拒绝，不登记其中一部分
            if (_operations.Count + batch.Count > _capacity)
            {
                return new Error(KernelErrors.OperationRegistryFull, KernelMessages.OperationRegistryFull, MessageArguments.Of(("capacity", _capacity)));
            }

            // 归属定义的权限码先登记：同组操作引用自己定义的码时，下面的核对要看得到它们
            // 权限登记表自己保证这一批全进或不进；之后的核对不过时在本锁内撤回，此时还没有任何操作引用这些码
            var registered = _permissions.AddRange(ownerId, permissions);
            if (registered.IsFailure)
            {
                return registered;
            }

            // 第三步：逐个操作经过挂上的核对（权限码、策略名等）
            foreach (var descriptor in batch.Values)
            {
                foreach (var check in _checks)
                {
                    // 有一项不过：撤回刚登记的权限码，整组不登记
                    if (check(descriptor) is { } error)
                    {
                        _permissions.RemoveRange(permissions);
                        return error;
                    }
                }
            }

            // 整组的核对在逐项之后：这一组还没写入，已登记的取当前内容，组内两项之间的冲突也由它看出
            if (batch.Count > 0 && _additionChecks.Count > 0)
            {
                var existing = All();
                var additions = batch.Values.OrderBy(static d => d.Id, StringComparer.Ordinal).ToList();
                // 第四步：整组一起核对，例如协议路由之间是否冲突
                foreach (var check in _additionChecks)
                {
                    // 整组不过：同样撤回权限码，一个操作也不写入
                    if (check(existing, additions) is { } error)
                    {
                        _permissions.RemoveRange(permissions);
                        return error;
                    }
                }
            }

            // 全部通过才写入操作，并换上新一代的变更令牌
            foreach (var (id, descriptor) in batch)
            {
                _operations[id] = descriptor;
            }

            changed = batch.Count > 0 || permissions.Count > 0 ? SwapChanges() : null;
        }

        // 订阅者的回调可能再读或再登记，所以在锁外通知
        Notify(changed);
        return Result.Success();
    }

    /// <summary>
    /// 撤回一个归属登记的全部操作与权限码
    /// </summary>
    /// <remarks>
    /// 插件宿主卸载插件时调用（ADR-0085），之后同一归属可以再经 <see cref="AddRange"/> 登记（换版本不用重启宿主）。与登记一样在本表的锁里一次完成：先撤回操作、再撤回权限码（<see cref="PermissionRegistry.RemoveOwnedBy"/>），与并发的登记互斥；读取不取锁，并发的调用按 ID 逐个查找，看到的每个操作要么还登记着、要么已撤回。撤回不经过挂上的核对，也不连带别的归属：别的归属的操作引用了被撤回的权限码时照旧登记着，授权判定时按策略不存在拒绝。撤回之后按 ID 调用这些操作得到 <see cref="KernelErrors.UnknownOperation"/>。没有登记过的归属什么都不做
    /// 撤回了操作或权限码时，在锁外触发 <see cref="GetChangeToken"/> 的令牌（ADR-0251）
    /// </remarks>
    /// <param name="ownerId">归属：特性或插件的清单 ID</param>
    /// <returns>撤回的操作数</returns>
    public int RemoveOwnedBy(string ownerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        // 与 AddRange 同一个锁：撤回与登记互斥，同一归属的再登记一定发生在撤回完成之后或之前，不会交错
        // 锁的次序与登记相同（先本表、再权限登记表），不会死锁
        int removed;
        RegistryChangeToken? changed;
        lock (_gate)
        {
            var owned = _operations.Values.Where(d => string.Equals(d.OwnerId, ownerId, StringComparison.Ordinal)).Select(static d => d.Id).ToList();
            // 先撤回操作再撤回权限码：撤回过程中不会出现还登记着、却引用了已撤回的本归属权限码的操作
            foreach (var id in owned)
            {
                _operations.TryRemove(id, out _);
            }

            var permissions = _permissions.RemoveOwnedBy(ownerId);
            removed = owned.Count;
            changed = removed > 0 || permissions > 0 ? SwapChanges() : null;
        }

        Notify(changed);
        return removed;
    }

    /// <summary>
    /// 登记表内容变化的令牌
    /// </summary>
    /// <remarks>
    /// 此后 <see cref="AddRange"/> 写入了操作或权限码、或 <see cref="RemoveOwnedBy"/> 撤回了操作或权限码时触发一次；登记失败、空组与没有登记过的归属不触发。触发之后再取得到的是新令牌。令牌在登记表的锁外触发，回调里可以读登记表，也可以再登记。协议适配器据此重建发布的端点、文档与 tool 表（ADR-0251）
    /// </remarks>
    /// <returns>当前这一代的令牌，触发一次之后要重新取</returns>
    public IChangeToken GetChangeToken()
    {
        // 在锁内取，与登记时换上新令牌互斥
        lock (_gate)
        {
            return _changes;
        }
    }

    /// <summary>
    /// 按操作 ID 查找
    /// </summary>
    /// <param name="id">操作 ID，区分大小写</param>
    /// <returns>操作的描述；没有登记时无值</returns>
    public Maybe<OperationDescriptor> Find(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return _operations.TryGetValue(id, out var descriptor) ? Maybe.Some(descriptor) : default;
    }

    /// <summary>
    /// 装配完成时核对操作引用的权限码，并对此后的登记逐个核对
    /// </summary>
    /// <remarks>
    /// 由 <c>AppBuilder.Build</c> 在全部特性配置完之后调用一次；有操作引用未登记的权限码时抛出携带 <see cref="KernelErrors.UnregisteredPermission"/> 的 <see cref="FrameworkException"/>，一次列出全部
    /// </remarks>
    internal void RequireRegisteredPermissions()
    {
        var unregistered = Enforce(UnregisteredPermissionOf);
        // 有操作引用了没人定义的权限码：属于装配错误，列出全部后终止启动
        if (unregistered.Count > 0)
        {
            var violations = unregistered.Select(static d => $"'{d.Id}' of '{d.OwnerId}' requires '{d.Contract.Permission}'");
            throw new FrameworkException(KernelErrors.UnregisteredPermission, $"Operations reference unregistered permission codes: {string.Join("; ", violations)}. Register each code with 'FeatureContext.AddPermission'.");
        }
    }

    /// <summary>
    /// 管道里没有授权中间件时，核对没有操作要求授权
    /// </summary>
    /// <remarks>
    /// 装配完成、Authorize 阶段为空时由应用构建器调用：契约声明了权限码、策略或二次验证的操作不会被判定，等于敞开，抛出 <see cref="KernelErrors.AuthorizationMissing"/>（一次列出全部）。此后登记的操作经同一核对，声明了它们即登记失败（ADR-0217、ADR-0365）
    /// </remarks>
    internal void RequireNoAuthorization()
    {
        var unguarded = Enforce(UnguardedOf);
        // 有操作要求授权却没有环节会判定：宁可不启动，也不让它们敞开
        if (unguarded.Count > 0)
        {
            var violations = unguarded.Select(static d => $"'{d.Id}' of '{d.OwnerId}' requires '{d.Contract.Permission ?? d.Contract.Policy ?? $"step-up within {d.Contract.StepUpMaxAge}s"}'");
            throw new FrameworkException(KernelErrors.AuthorizationMissing, $"Operations declare permissions, policies or step-up authentication, but no middleware runs in the Authorize stage, so they would never be checked: {string.Join("; ", violations)}. Assemble a 'security.authorization@1' provider, or remove the requirements.");
        }
    }

    /// <summary>
    /// 全部操作，按 ID 排序
    /// </summary>
    /// <returns>调用时刻的快照，之后的登记不会反映进来</returns>
    public IReadOnlyList<OperationDescriptor> All() => _operations.Values.OrderBy(static d => d.Id, StringComparer.Ordinal).ToList();

    /// <summary>
    /// 暴露给指定协议的操作，按 ID 排序
    /// </summary>
    /// <param name="protocol">协议，可以是多个的组合，组合时要全部暴露才算</param>
    /// <returns>暴露给该协议的操作</returns>
    public IReadOnlyList<OperationDescriptor> ExposedTo(Expose protocol)
        => _operations.Values.Where(d => d.Contract.IsExposedTo(protocol)).OrderBy(static d => d.Id, StringComparer.Ordinal).ToList();

    /// <summary>
    /// 核对已登记的全部操作，并让此后每次登记的每一项都经过同一核对
    /// </summary>
    /// <remarks>
    /// 供容器建好才有判定依据的子系统使用：授权能力启动时才知道有哪些策略，经它核对契约的策略名（ADR-0080）。返回已登记的操作里不通过的（按 ID 排序），由调用方决定怎样失败（通常是启动失败）；此后 <see cref="AddRange"/> 的任一项不通过，整组不登记并返回核对给出的错误
    /// </remarks>
    /// <param name="check">核对一项：通过返回 <see langword="null"/>，否则返回错误</param>
    /// <returns>已登记的操作里不通过的，按 ID 排序；全部通过时为空</returns>
    public IReadOnlyList<OperationDescriptor> Enforce(Func<OperationDescriptor, Error?> check)
    {
        ArgumentNullException.ThrowIfNull(check);
        // 核对与挂上在同一个锁里：不会有操作在核对之后、挂上之前登记而漏过（插件的重试与运行期加载可能与启动并发）
        lock (_gate)
        {
            var failing = All().Where(descriptor => check(descriptor) is not null).ToList();
            _checks.Add(check);
            return failing;
        }
    }

    /// <summary>
    /// 核对已登记的全部操作，并让此后每次登记的整组与当时已登记的一起经过同一核对
    /// </summary>
    /// <remarks>
    /// 供要把新增的一组与已登记的放在一起比较的约束使用（ADR-0251）：协议适配器推导出的路由、tool 名不能重复，同一组里的两项之间也不能，逐项的 <see cref="Enforce"/> 看不到组里的其他项。挂上时以（空、已登记的全部）调用一次，返回它给出的错误，由调用方决定怎样失败（通常是启动失败）；此后 <see cref="AddRange"/> 在写入之前以（当时已登记的、这一组）调用，不通过即整组不登记、已写进的权限码撤回，返回核对给出的错误。两个列表都按 ID 排序。核对在登记表的锁里调用，里面不能登记或撤回
    /// </remarks>
    /// <param name="check">核对：参数依次是已登记的与新增的操作，通过返回 <see langword="null"/>，否则返回错误</param>
    /// <returns>挂上时已登记的操作不通过的错误；都通过为 <see langword="null"/></returns>
    public Error? EnforceAdditions(Func<IReadOnlyList<OperationDescriptor>, IReadOnlyList<OperationDescriptor>, Error?> check)
    {
        ArgumentNullException.ThrowIfNull(check);
        // 核对与挂上在同一个锁里：不会有一组在核对之后、挂上之前登记而漏过
        lock (_gate)
        {
            var failure = check([], All());
            _additionChecks.Add(check);
            return failure;
        }
    }

    /// <summary>
    /// 换上新一代的变更令牌
    /// </summary>
    /// <remarks>
    /// 只在 <see cref="_gate"/> 内调用；返回的旧一代由调用方在锁外经 <see cref="Notify"/> 触发
    /// </remarks>
    /// <returns>换下的旧令牌，由调用方在锁外触发</returns>
    private RegistryChangeToken SwapChanges()
    {
        var previous = _changes;
        _changes = new RegistryChangeToken();
        return previous;
    }

    /// <summary>
    /// 触发旧一代的变更令牌
    /// </summary>
    /// <remarks>
    /// 在锁外调用：订阅者的回调同步执行，可能回头读登记表或再登记
    /// </remarks>
    /// <param name="previous">换下的旧令牌；为 <see langword="null"/> 表示没有变化，不通知</param>
    private static void Notify(RegistryChangeToken? previous) => previous?.Fire();

    /// <summary>
    /// 操作要求授权而管道里没有判定者时的错误
    /// </summary>
    /// <remarks>
    /// 契约没有权限码、策略与二次验证时为 <see langword="null"/>
    /// </remarks>
    /// <param name="descriptor">操作描述符</param>
    /// <returns>缺少授权判定者的错误；没有要求授权时为 <see langword="null"/></returns>
    private static Error? UnguardedOf(OperationDescriptor descriptor)
        => descriptor.Contract.Permission is not null || descriptor.Contract.Policy is not null || descriptor.Contract.StepUpMaxAge is not null
            ? Error.Validation(KernelErrors.AuthorizationMissing, KernelMessages.OperationAuthorizationMissing, MessageArguments.Of(("id", descriptor.Id), ("owner", descriptor.OwnerId)))
            : null;

    /// <summary>
    /// 操作引用了未登记的权限码时的错误
    /// </summary>
    /// <param name="descriptor">操作描述符</param>
    /// <returns>权限码未登记的错误；没有要求权限或权限码已登记时为 <see langword="null"/></returns>
    private Error? UnregisteredPermissionOf(OperationDescriptor descriptor)
        => descriptor.Contract.Permission is { } code && !_permissions.Find(code).HasValue
            ? Error.Validation(KernelErrors.UnregisteredPermission, KernelMessages.OperationPermissionUnregistered, MessageArguments.Of(("id", descriptor.Id), ("owner", descriptor.OwnerId), ("permission", code)))
            : null;
}
