// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using XiHan.Framework.Domain.Specifications;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Filters;

/// <summary>
/// 一个作用域里的实体过滤器
/// </summary>
/// <remarks>
/// 作用域服务：每个实体类型的每个过滤器在作用域里只解析一次，之后按当前的暂停状态合并成一条规约（RFC-0005「实体过滤器」，ADR-0367）。仓储与 Provider 的直查入口经 <see cref="CriteriaAsync{TEntity}"/> 取条件；应用经 <see cref="Suspend"/> 暂停某个过滤器
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed partial class EntityFilters
{
    /// <summary>
    /// 作用域的服务
    /// </summary>
    private readonly IServiceProvider _services;

    /// <summary>
    /// 暂停时写日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 保护下面三个字段
    /// </summary>
    private readonly Lock _gate = new();

    /// <summary>
    /// 实体类型 → 解析出的各过滤器条件
    /// </summary>
    /// <remarks>
    /// 值是 <c>Task&lt;IReadOnlyList&lt;(string, EntityFilterCriteria&lt;TEntity&gt;)&gt;&gt;</c>：同一作用域里并发的第一次取用共用一次解析
    /// </remarks>
    private readonly Dictionary<Type, object> _resolved = [];

    /// <summary>
    /// 实体类型 → 按某个暂停版本合并好的规约
    /// </summary>
    /// <remarks>
    /// 暂停状态不变时复用同一个规约实例，内存判定的编译只做一次
    /// </remarks>
    private readonly Dictionary<Type, (int Version, object? Specification)> _combined = [];

    /// <summary>
    /// 过滤器名 → 暂停的层数
    /// </summary>
    private readonly Dictionary<string, int> _suspended = new(StringComparer.Ordinal);

    /// <summary>
    /// 暂停状态的版本
    /// </summary>
    /// <remarks>
    /// 每次暂停与恢复加一，合并结果据此失效
    /// </remarks>
    private int _version;

    /// <summary>
    /// 创建作用域的实体过滤器
    /// </summary>
    /// <param name="services">作用域的服务</param>
    /// <param name="loggerFactory">日志工厂；没有时不写日志</param>
    public EntityFilters(IServiceProvider services, ILoggerFactory? loggerFactory = null)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<EntityFilters>();
    }

    /// <summary>
    /// 取实体当前生效的合并条件
    /// </summary>
    /// <remarks>
    /// 不限制时为 <see langword="null"/>；有过滤器给出不匹配任何行时是恒假的规约。过滤器返回失败时抛出 <see cref="EntityFilterException"/>
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>各过滤器条件取与的规约；不限制时为 <see langword="null"/></returns>
    public async ValueTask<ISpecification<TEntity>?> CriteriaAsync<TEntity>(CancellationToken cancellationToken)
        where TEntity : class
    {
        // 先取本作用域解析好的各过滤器条件；首次取用才真正调用过滤器
        var resolved = await ResolveAsync<TEntity>(cancellationToken).ConfigureAwait(false);
        // 实体没有登记过滤器：不限制
        if (resolved.Count == 0)
        {
            return null;
        }

        // 读缓存、合并与写缓存在同一把锁内，暂停状态不会在中途改变
        lock (_gate)
        {
            // 上次合并之后没有暂停或恢复过：直接用缓存
            if (_combined.TryGetValue(typeof(TEntity), out var cached) && cached.Version == _version)
            {
                return (ISpecification<TEntity>?)cached.Specification;
            }

            var combined = Combine(resolved);
            _combined[typeof(TEntity)] = (_version, combined);
            return combined;
        }
    }

    /// <summary>
    /// 在本作用域里暂停一个过滤器
    /// </summary>
    /// <remarks>
    /// 释放返回值即恢复；可以嵌套，层数归零才恢复。每次暂停记一条日志并同步通知每个 <see cref="IEntityFilterBypassObserver"/>
    /// </remarks>
    /// <param name="name">过滤器名</param>
    /// <param name="reason">暂停的原因，进日志与审计</param>
    /// <returns>释放它即恢复这一层暂停；重复释放只恢复一次</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> 或 <paramref name="reason"/> 为空白</exception>
    public IDisposable Suspend(string name, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        // 第一步：层数加一，并推进版本，让合并好的条件作废重算
        lock (_gate)
        {
            _suspended[name] = _suspended.GetValueOrDefault(name) + 1;
            _version++;
        }

        // 第二步：记日志并同步通知观察者，谁为什么绕过了过滤都留痕
        LogSuspended(_logger, name, reason);
        var invocation = _services.GetService<IInvocationAccessor>() is { } accessor ? accessor.Current : default;
        foreach (var observer in _services.GetServices<IEntityFilterBypassObserver>())
        {
            observer.OnSuspended(new EntityFilterBypass(name, reason, invocation));
        }

        return new Resumption(this, name);
    }

    /// <summary>
    /// 过滤器在本作用域里是否暂停着
    /// </summary>
    /// <param name="name">过滤器名</param>
    /// <returns>至少有一层暂停还没恢复为真</returns>
    public bool IsSuspended(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (_gate)
        {
            return _suspended.ContainsKey(name);
        }
    }

    /// <summary>
    /// 按当前暂停状态合并各过滤器的条件
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="resolved">各过滤器的名字与条件</param>
    /// <returns>取与之后的规约；没有剩下任何限制时为 <see langword="null"/></returns>
    private Specification<TEntity>? Combine<TEntity>(IReadOnlyList<(string Name, EntityFilterCriteria<TEntity> Criteria)> resolved)
        where TEntity : class
    {
        Specification<TEntity>? combined = null;
        foreach (var (name, criteria) in resolved)
        {
            // 暂停着的过滤器与声明不限制的过滤器不参与合并
            if (_suspended.ContainsKey(name) || criteria.IsUnrestricted)
            {
                continue;
            }

            // 一个过滤器不匹配任何行，取与之后也不匹配任何行，不必再看别的
            if (criteria.MatchesNothing)
            {
                return Nothing<TEntity>.Instance;
            }

            // 第一个有规约的作为起点，之后的逐个取与
            var specification = criteria.Specification!;
            combined = combined is null ? new Specification<TEntity>(specification.Criteria) : combined.And(specification);
        }

        return combined;
    }

    /// <summary>
    /// 解析实体的全部过滤器，一个作用域只解析一次
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>各过滤器的名字与条件</returns>
    private Task<IReadOnlyList<(string Name, EntityFilterCriteria<TEntity> Criteria)>> ResolveAsync<TEntity>(CancellationToken cancellationToken)
        where TEntity : class
    {
        // 查缓存与放入任务在同一把锁内，并发取用不会各解析一遍
        lock (_gate)
        {
            // 已经解析过或正在解析：共用同一个任务
            if (_resolved.TryGetValue(typeof(TEntity), out var existing))
            {
                return (Task<IReadOnlyList<(string, EntityFilterCriteria<TEntity>)>>)existing;
            }

            // 解析的任务放进缓存再等待：同一作用域里并发的第一次取用共用它；失败的任务也留着，同一调用里再取得到同一个失败
            var task = LoadAsync<TEntity>(cancellationToken);
            _resolved[typeof(TEntity)] = task;
            return task;
        }
    }

    /// <summary>
    /// 逐个调用实体的过滤器
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>各过滤器的名字与条件，按登记顺序；没有登记时为空列表</returns>
    private async Task<IReadOnlyList<(string Name, EntityFilterCriteria<TEntity> Criteria)>> LoadAsync<TEntity>(CancellationToken cancellationToken)
        where TEntity : class
    {
        var filters = _services.GetServices<IEntityFilter<TEntity>>().ToList();
        // 实体没有登记过滤器：不必建上下文
        if (filters.Count == 0)
        {
            return [];
        }

        // 把当前调用交给过滤器，它据此判断调用方能看哪些行；不在调用里时用默认值
        var context = new EntityFilterContext(_services, _services.GetService<IInvocationAccessor>() is { } accessor ? accessor.Current : default);
        var resolved = new List<(string, EntityFilterCriteria<TEntity>)>(filters.Count);
        // 逐个取条件：任何一个失败都整体抛出，不会漏掉一道过滤继续查
        foreach (var filter in filters)
        {
            var name = filter.Name;
            // 名字用来暂停与排错，空白属于实现错误
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new InvalidOperationException($"An entity filter of '{typeof(TEntity).Name}' ({filter.GetType().FullName}) has a blank name.");
            }

            var result = await filter.ResolveAsync(context, cancellationToken).ConfigureAwait(false);
            // 过滤器自己返回了失败：带着它的名字与错误抛出，由上层转为结果
            if (!result.TryGetValue(out var criteria))
            {
                throw new EntityFilterException(name, result.Error!);
            }

            resolved.Add((name, criteria ?? throw new InvalidOperationException($"Entity filter '{name}' returned no criteria.")));
        }

        return resolved;
    }

    /// <summary>
    /// 暂停记一条日志
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="filter">过滤器名</param>
    /// <param name="reason">暂停的原因</param>
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Entity filter '{Filter}' suspended: {Reason}")]
    private static partial void LogSuspended(ILogger logger, string filter, string reason);

    /// <summary>
    /// 恢复一层暂停
    /// </summary>
    /// <param name="name">过滤器名</param>
    private void Resume(string name)
    {
        // 减层数与推进版本在同一把锁内
        lock (_gate)
        {
            // 已经没有暂停：不必恢复
            if (!_suspended.TryGetValue(name, out var depth))
            {
                return;
            }

            // 最后一层：恢复生效；还有外层暂停时只减一层
            if (depth <= 1)
            {
                _suspended.Remove(name);
            }
            else
            {
                _suspended[name] = depth - 1;
            }

            // 推进版本，让合并好的条件作废重算
            _version++;
        }
    }

    /// <summary>
    /// 释放即恢复一层暂停
    /// </summary>
    /// <param name="owner">所属的作用域过滤器</param>
    /// <param name="name">过滤器名</param>
    private sealed class Resumption(EntityFilters owner, string name) : IDisposable
    {
        /// <summary>
        /// 是否已经恢复
        /// </summary>
        /// <remarks>
        /// 重复释放只恢复一次
        /// </remarks>
        private int _disposed;

        /// <inheritdoc />
        public void Dispose()
        {
            // 原子地标记已恢复，只有第一次释放减层数
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.Resume(name);
            }
        }
    }

    /// <summary>
    /// 恒假的规约
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    private static class Nothing<TEntity>
        where TEntity : class
    {
        /// <summary>
        /// 共用的实例
        /// </summary>
        public static readonly Specification<TEntity> Instance = new(static _ => false);
    }
}
