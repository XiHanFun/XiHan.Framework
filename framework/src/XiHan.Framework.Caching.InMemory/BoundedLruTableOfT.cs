// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Caching.Abstractions.Stores;

namespace XiHan.Framework.Caching.InMemory;

/// <summary>
/// 有界 LRU 表
/// </summary>
/// <remarks>
/// 所有操作在一把锁内完成，过期在访问时清理，满时淘汰最久未访问的条目；批量方法一次加锁逐项处理
/// </remarks>
/// <typeparam name="TValue">值的类型</typeparam>
/// <param name="capacity">条目数上限</param>
/// <param name="defaultTimeToLive">写入时没给过期选项时用的存活时间</param>
/// <param name="timeProvider">时间源</param>
internal sealed class BoundedLruTable<TValue>(int capacity, TimeSpan defaultTimeToLive, TimeProvider timeProvider)
    where TValue : class
{
    /// <summary>
    /// 键到链表节点的索引
    /// </summary>
    /// <remarks>
    /// 键区分大小写
    /// </remarks>
    private readonly Dictionary<string, LinkedListNode<Entry>> _index = new(StringComparer.Ordinal);

    /// <summary>
    /// 按最近访问排序的链表：头部最新，尾部最久未访问，满时从尾部淘汰
    /// </summary>
    private readonly LinkedList<Entry> _recency = new();

    /// <summary>
    /// 保护索引与链表的锁
    /// </summary>
    /// <remarks>
    /// 所有公开操作都在它之内完成
    /// </remarks>
    private readonly Lock _gate = new();

    /// <summary>
    /// 当前条目数（含尚未被访问清理的过期条目）
    /// </summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _index.Count;
            }
        }
    }

    /// <summary>
    /// 读取未过期的值
    /// </summary>
    /// <remarks>
    /// 不存在或已过期返回 <see langword="null"/>。命中会刷新最近使用顺序，滑动过期的条目同时延长到期时刻
    /// </remarks>
    /// <param name="key">键</param>
    /// <returns>未过期的值；不存在或已过期时为 <see langword="null"/></returns>
    public TValue? Get(string key)
    {
        lock (_gate)
        {
            return Read(key);
        }
    }

    /// <summary>
    /// 批量读取
    /// </summary>
    /// <remarks>
    /// 一次加锁逐键读取，语义同 <see cref="Get"/>；结果与键顺序一一对应
    /// </remarks>
    /// <param name="keys">要读取的键</param>
    /// <returns>与 <paramref name="keys"/> 一一对应；不存在或已过期的位置为 <see langword="null"/></returns>
    public TValue?[] GetMany(IReadOnlyList<string> keys)
    {
        var values = new TValue?[keys.Count];
        // 一次加锁读完整批，读到的是同一时刻的状态
        lock (_gate)
        {
            for (var index = 0; index < keys.Count; index++)
            {
                values[index] = Read(keys[index]);
            }
        }

        return values;
    }

    /// <summary>
    /// 写入或覆盖
    /// </summary>
    /// <remarks>
    /// 满时先淘汰最久未访问的条目
    /// </remarks>
    /// <param name="key">键</param>
    /// <param name="value">要写入的值</param>
    /// <param name="options">过期选项</param>
    public void Set(string key, TValue value, CacheEntryOptions options)
    {
        lock (_gate)
        {
            Write(key, value, options);
        }
    }

    /// <summary>
    /// 批量写入：一次加锁逐项写入，同一键出现多次后者覆盖
    /// </summary>
    /// <param name="entries">要写入的键、值与各自的过期选项</param>
    public void SetMany(IReadOnlyList<(string Key, TValue Value, CacheEntryOptions Options)> entries)
    {
        lock (_gate)
        {
            foreach (var (key, value, options) in entries)
            {
                Write(key, value, options);
            }
        }
    }

    /// <summary>
    /// 不存在（或已过期）才写入
    /// </summary>
    /// <remarks>
    /// 写入返回 <see langword="true"/>。检查与写入在同一把锁内，因此是原子的
    /// </remarks>
    /// <param name="key">键</param>
    /// <param name="value">要写入的值</param>
    /// <param name="options">过期选项</param>
    /// <returns>写入了为真；已有未过期的条目为假</returns>
    public bool TryAdd(string key, TValue value, CacheEntryOptions options)
    {
        // 检查与写入在同一把锁内，并发写同一个键只有一个成功
        lock (_gate)
        {
            // 已有未过期的条目：不覆盖
            if (Live(key) is not null)
            {
                return false;
            }

            Write(key, value, options);
            return true;
        }
    }

    /// <summary>
    /// 删除未过期的条目
    /// </summary>
    /// <remarks>
    /// 给定 <paramref name="condition"/> 时只在当前值满足条件才删除（比较删）。删除返回 <see langword="true"/>
    /// </remarks>
    /// <param name="key">键</param>
    /// <param name="condition">当前值要满足的条件；<see langword="null"/> 表示无条件删除</param>
    /// <returns>删除了为真；不存在、已过期或不满足条件为假</returns>
    public bool Remove(string key, Func<TValue, bool>? condition = null)
    {
        lock (_gate)
        {
            return Delete(key, condition);
        }
    }

    /// <summary>
    /// 当前值满足条件时把到期时刻重设为现在加 <paramref name="timeToLive"/>
    /// </summary>
    /// <remarks>
    /// 重设返回 <see langword="true"/>。比较与重设在同一把锁内，因此是原子的；滑动窗口不变，条目移到最近使用
    /// </remarks>
    /// <param name="key">键</param>
    /// <param name="condition">当前值要满足的条件</param>
    /// <param name="timeToLive">从现在起重新计算的存活时间</param>
    /// <returns>重设了为真；不存在、已过期或不满足条件为假</returns>
    public bool Refresh(string key, Func<TValue, bool> condition, TimeSpan timeToLive)
    {
        lock (_gate)
        {
            // 已过期的条目视为不存在：比较不会匹配到它，到期之后别人取得的锁也续不到旧持有者手里
            var node = Live(key);
            if (node is null || !condition(node.Value.Value))
            {
                return false;
            }

            node.Value.ExpiresAt = ExpiresIn(timeToLive);
            _recency.Remove(node);
            _recency.AddFirst(node);
            return true;
        }
    }

    /// <summary>
    /// 批量删除
    /// </summary>
    /// <remarks>
    /// 一次加锁逐键删除；结果与键顺序一一对应，同一键出现多次第二次为 <see langword="false"/>
    /// </remarks>
    /// <param name="keys">要删除的键</param>
    /// <returns>与 <paramref name="keys"/> 一一对应；删除前存在且未过期的位置为真</returns>
    public bool[] RemoveMany(IReadOnlyList<string> keys)
    {
        var results = new bool[keys.Count];
        // 一次加锁删完整批，别的调用看不到只删了一半的状态
        lock (_gate)
        {
            for (var index = 0; index < keys.Count; index++)
            {
                results[index] = Delete(keys[index], null);
            }
        }

        return results;
    }

    /// <summary>
    /// 按前缀分页列出仍存活的键
    /// </summary>
    /// <remarks>
    /// 按键的序数顺序分页，续页标记是上一页最后一个键；不更新访问顺序（ADR-0055）
    /// </remarks>
    /// <param name="query">前缀、每页条数与续页标记，由调用方先校验</param>
    /// <returns>一页键；没有下一页时不带续页标记</returns>
    public CacheKeyPage ListKeys(CacheKeyQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        List<string> keys;
        // 锁内只取出排好序的键，后面的换算放到锁外
        lock (_gate)
        {
            var now = timeProvider.GetUtcNow();
            var after = query.ContinuationToken;
            // 多取一个判断是否还有下一页
            keys = [.. _index.Values
                .Where(node => node.Value.Key.StartsWith(query.Prefix, StringComparison.Ordinal) && node.Value.ExpiresAt > now && (after is null || string.CompareOrdinal(node.Value.Key, after) > 0))
                .Select(static node => node.Value.Key)
                .Order(StringComparer.Ordinal)
                .Take(query.PageSize + 1)];
        }

        // 多取到的那一个只说明还有下一页，不返回
        var page = keys.Take(query.PageSize).Select(static key => new CacheKey(key)).ToList();
        return new CacheKeyPage { Items = page, ContinuationToken = keys.Count > query.PageSize ? page[^1].Value : null };
    }

    /// <summary>
    /// 读一个仍存活的条目，不更新访问顺序与滑动过期
    /// </summary>
    /// <remarks>
    /// 不存在或已过期为 <see langword="null"/>
    /// </remarks>
    /// <param name="key">键</param>
    /// <returns>值、剩余存活时间与滑动窗口；不存在或已过期时为 <see langword="null"/></returns>
    public (TValue Value, TimeSpan? TimeToLive, TimeSpan? Sliding)? Peek(string key)
    {
        // 查找与换算剩余时间在同一把锁内，不会读到改了一半的到期时刻
        lock (_gate)
        {
            var now = timeProvider.GetUtcNow();
            // 不存在，或到期了还没被清理：都当作没有
            if (!_index.TryGetValue(key, out var node) || node.Value.ExpiresAt <= now)
            {
                return null;
            }

            var expiresAt = node.Value.ExpiresAt;
            return (node.Value.Value, expiresAt == DateTimeOffset.MaxValue ? null : expiresAt - now, node.Value.Sliding);
        }
    }

    /// <summary>
    /// 删除前缀下的全部条目，返回其中仍存活的个数
    /// </summary>
    /// <remarks>
    /// 前缀为空或不合法抛出 <see cref="ArgumentException"/>
    /// </remarks>
    /// <param name="prefix">要删除的键的前缀，不能为空</param>
    /// <returns>删除的条目里未过期的个数</returns>
    public long RemoveByPrefix(string prefix)
    {
        if (string.IsNullOrEmpty(prefix) || !CacheKey.IsValidPrefix(prefix))
        {
            throw new ArgumentException($"Cache key prefix '{prefix}' is invalid or empty.", nameof(prefix));
        }

        // 整批在一把锁内删除，别的调用看不到只删了一半的状态
        lock (_gate)
        {
            var now = timeProvider.GetUtcNow();
            var matched = _index.Values.Where(node => node.Value.Key.StartsWith(prefix, StringComparison.Ordinal)).ToList();
            var live = 0;
            // 过期未清理的也顺手删掉，但只有未过期的计入返回值
            foreach (var node in matched)
            {
                live += node.Value.ExpiresAt > now ? 1 : 0;
                Evict(node);
            }

            return live;
        }
    }

    /// <summary>
    /// 清空全部条目
    /// </summary>
    public void Clear()
    {
        // 索引与链表一起清空
        lock (_gate)
        {
            _index.Clear();
            _recency.Clear();
        }
    }

    /// <summary>
    /// 读取未过期的值，命中时刷新最近使用顺序并延长滑动过期
    /// </summary>
    /// <remarks>
    /// 须在锁内调用
    /// </remarks>
    /// <param name="key">键</param>
    /// <returns>未过期的值；不存在或已过期时为 <see langword="null"/></returns>
    private TValue? Read(string key)
    {
        var node = Live(key);
        // 不存在或已过期：未命中
        if (node is null)
        {
            return null;
        }

        // 滑动过期：每次命中都把到期时刻推后一个窗口
        if (node.Value.Sliding is { } sliding)
        {
            node.Value.ExpiresAt = ExpiresIn(sliding);
        }

        // 移到链表头部表示最近使用
        _recency.Remove(node);
        _recency.AddFirst(node);
        return node.Value.Value;
    }

    /// <summary>
    /// 删除未过期的条目，给定条件时只在当前值满足条件才删除
    /// </summary>
    /// <remarks>
    /// 须在锁内调用
    /// </remarks>
    /// <param name="key">键</param>
    /// <param name="condition">当前值要满足的条件；<see langword="null"/> 表示无条件删除</param>
    /// <returns>删除了为真；不存在、已过期或不满足条件为假</returns>
    private bool Delete(string key, Func<TValue, bool>? condition)
    {
        // 已过期的条目视为不存在，比较删也不会匹配到它
        var node = Live(key);
        if (node is null || (condition is not null && !condition(node.Value.Value)))
        {
            return false;
        }

        Evict(node);
        return true;
    }

    /// <summary>
    /// 取出未过期的节点
    /// </summary>
    /// <remarks>
    /// 不存在返回 <see langword="null"/>，已过期则顺手清理并返回 <see langword="null"/>。须在锁内调用
    /// </remarks>
    /// <param name="key">键</param>
    /// <returns>未过期的节点；不存在或已过期时为 <see langword="null"/></returns>
    private LinkedListNode<Entry>? Live(string key)
    {
        // 表里没有这个键
        if (!_index.TryGetValue(key, out var node))
        {
            return null;
        }

        // 还没到期：可以用
        if (node.Value.ExpiresAt > timeProvider.GetUtcNow())
        {
            return node;
        }

        // 惰性过期：没有后台清理线程，访问时发现到期就立即移除
        Evict(node);
        return null;
    }

    /// <summary>
    /// 无条件写入
    /// </summary>
    /// <remarks>
    /// 移除同键旧条目，按需淘汰最久未访问的条目腾出容量，再把新条目放到链表头部。须在锁内调用
    /// </remarks>
    /// <param name="key">键</param>
    /// <param name="value">要写入的值</param>
    /// <param name="options">过期选项</param>
    private void Write(string key, TValue value, CacheEntryOptions options)
    {
        // 覆盖写先移除旧节点，避免同键占两个位置
        if (_index.TryGetValue(key, out var existing))
        {
            Evict(existing);
        }

        // 容量有界：从链表尾部淘汰最久未访问的条目，直到腾出一个位置
        while (_index.Count >= capacity && _recency.Last is { } oldest)
        {
            Evict(oldest);
        }

        // 到期时刻的取值优先级：绝对存活 > 滑动窗口 > 表的默认存活；滑动窗口另存一份供读取时延长
        var entry = new Entry(key, value)
        {
            Sliding = options.SlidingExpiration,
            ExpiresAt = ExpiresIn(options.TimeToLive ?? options.SlidingExpiration ?? defaultTimeToLive),
        };
        _index[key] = _recency.AddFirst(entry);
    }

    /// <summary>
    /// 从现在起存活 <paramref name="timeToLive"/> 的到期时刻
    /// </summary>
    /// <param name="timeToLive">存活时间</param>
    /// <returns>到期时刻；超出能表示的范围时为 <see cref="DateTimeOffset.MaxValue"/>，即不过期</returns>
    private DateTimeOffset ExpiresIn(TimeSpan timeToLive)
    {
        var now = timeProvider.GetUtcNow();
        return timeToLive < DateTimeOffset.MaxValue - now ? now + timeToLive : DateTimeOffset.MaxValue;
    }

    /// <summary>
    /// 同时从索引与链表移除节点
    /// </summary>
    /// <remarks>
    /// 须在锁内调用
    /// </remarks>
    /// <param name="node">要移除的节点</param>
    private void Evict(LinkedListNode<Entry> node)
    {
        _index.Remove(node.Value.Key);
        _recency.Remove(node);
    }

    /// <summary>
    /// 表中的一个条目：键、值与过期信息
    /// </summary>
    /// <param name="key">键</param>
    /// <param name="value">值</param>
    private sealed class Entry(string key, TValue value)
    {
        /// <summary>
        /// 条目的键
        /// </summary>
        public string Key { get; } = key;

        /// <summary>
        /// 条目的值
        /// </summary>
        public TValue Value { get; } = value;

        /// <summary>
        /// 滑动窗口
        /// </summary>
        /// <remarks>
        /// <see langword="null"/> 表示不滑动
        /// </remarks>
        public TimeSpan? Sliding { get; init; }

        /// <summary>
        /// 到期时刻
        /// </summary>
        /// <remarks>
        /// 滑动过期的条目在每次读取后更新
        /// </remarks>
        public DateTimeOffset ExpiresAt { get; set; }
    }
}
