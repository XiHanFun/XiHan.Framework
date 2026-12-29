// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;

namespace XiHan.Framework.Configuration.Abstractions;

/// <summary>
/// 以一份可整体替换的键值表实现 <see cref="IConfigurationProvider"/>
/// </summary>
/// <remarks>
/// 替换时触发重载令牌。本包只能引用抽象包，所以不派生自 <c>ConfigurationProvider</c>
/// </remarks>
internal abstract class KeyValueConfigurationProvider : IConfigurationProvider, IDisposable
{
    /// <summary>
    /// 保护键值表与令牌的锁
    /// </summary>
    private readonly Lock _lock = new();

    /// <summary>
    /// 当前键值表
    /// </summary>
    private Dictionary<string, string?> _data = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 当前重载令牌的源
    /// </summary>
    /// <remarks>
    /// 替换数据时取消并换新
    /// </remarks>
    private CancellationTokenSource _reload = new();

    /// <inheritdoc />
    public abstract void Load();

    /// <inheritdoc />
    public bool TryGet(string key, out string? value)
    {
        lock (_lock)
        {
            return _data.TryGetValue(key, out value);
        }
    }

    /// <inheritdoc />
    public void Set(string key, string? value)
    {
        lock (_lock)
        {
            _data[key] = value;
        }
    }

    /// <inheritdoc />
    public IChangeToken GetReloadToken()
    {
        lock (_lock)
        {
            return new CancellationChangeToken(_reload.Token);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc />
    public IEnumerable<string> GetChildKeys(IEnumerable<string> earlierKeys, string? parentPath)
    {
        var results = new List<string>();
        // 锁内收集直接下级的键名；同一个键名可能收到多次，去重由配置框架负责
        lock (_lock)
        {
            foreach (var key in _data.Keys)
            {
                // 没有上级路径：取每个键的第一段
                if (parentPath is null)
                {
                    results.Add(Segment(key, 0));
                }
                else if (key.Length > parentPath.Length && key.StartsWith(parentPath, StringComparison.OrdinalIgnoreCase) && key[parentPath.Length] == ':')
                {
                    // 键在上级路径之下：取紧接着的那一段；要求后面正好是冒号，A:Bc 不算在 A:B 之下
                    results.Add(Segment(key, parentPath.Length + 1));
                }
            }
        }

        results.AddRange(earlierKeys);
        results.Sort(ConfigurationKeyOrder.Instance);
        return results;
    }

    /// <summary>
    /// 释放：派生类先停自己的后台工作再调用基类
    /// </summary>
    /// <param name="disposing">由 <c>Dispose()</c> 调用为真；由终结器调用为假</param>
    protected virtual void Dispose(bool disposing)
    {
        // 由终结器调用：不碰其他托管对象
        if (!disposing)
        {
            return;
        }

        lock (_lock)
        {
            _reload.Dispose();
        }
    }

    /// <summary>
    /// 当前键值表的副本
    /// </summary>
    /// <returns>独立的副本，改它不影响当前的键值表；键不分大小写</returns>
    protected Dictionary<string, string?> Snapshot()
    {
        lock (_lock)
        {
            return new Dictionary<string, string?>(_data, StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// 整体替换键值表
    /// </summary>
    /// <remarks>
    /// <paramref name="notify"/> 为真且键值有变化时触发重载令牌（首次加载不触发）；重读到同样的内容不触发，订阅者不会因为轮询而反复重绑
    /// </remarks>
    /// <param name="values">新的全部键值</param>
    /// <param name="notify">内容有变化时是否触发重载令牌</param>
    protected void Replace(IReadOnlyDictionary<string, string?> values, bool notify)
    {
        CancellationTokenSource previous;
        // 比较、换表与换令牌在同一把锁内，并发的替换不会交错
        lock (_lock)
        {
            var changed = !SameValues(_data, values);
            _data = new Dictionary<string, string?>(values, StringComparer.OrdinalIgnoreCase);
            // 首次加载或内容没变：键值已换上，不惊动订阅者
            if (!notify || !changed)
            {
                return;
            }

            // 先换上新令牌再取消旧令牌：订阅者在回调里重新取令牌时拿到的已是新的
            previous = _reload;
            _reload = new CancellationTokenSource();
        }

        // 触发旧令牌放到锁外，订阅者的回调不在锁内执行
        previous.Cancel();
        previous.Dispose();
    }

    /// <summary>
    /// 两份键值表是否相同
    /// </summary>
    /// <remarks>
    /// 键不分大小写，值按序数比较
    /// </remarks>
    /// <param name="current">当前的键值表</param>
    /// <param name="next">要换上的键值表</param>
    /// <returns>键与值都相同为真</returns>
    private static bool SameValues(Dictionary<string, string?> current, IReadOnlyDictionary<string, string?> next)
    {
        // 条数不同，内容一定不同
        if (current.Count != next.Count)
        {
            return false;
        }

        foreach (var (key, value) in next)
        {
            // 少了键或值变了；条数已经相同，不用再反过来查一遍
            if (!current.TryGetValue(key, out var existing) || !string.Equals(existing, value, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 键从 <paramref name="start"/> 起到下一个分隔符之前的一段
    /// </summary>
    /// <param name="key">完整的配置键</param>
    /// <param name="start">这一段的起始位置</param>
    /// <returns>两个分隔符之间的文本；后面没有分隔符时取到末尾</returns>
    private static string Segment(string key, int start)
    {
        var end = key.IndexOf(':', start);
        return end < 0 ? key[start..] : key[start..end];
    }
}
