// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Storage;

namespace XiHan.Framework.Workflow.InMemory;

/// <summary>
/// 进程内实例锁
/// </summary>
/// <remarks>
/// 每个实例一个信号量，没人用时回收；等待超过 <see cref="WorkflowOptions.LockTimeout"/> → <see cref="WorkflowErrors.LockTimeout"/>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class InMemoryWorkflowInstanceLock : IWorkflowInstanceLock, IDisposable
{
    /// <summary>
    /// 保护表的锁
    /// </summary>
    private readonly Lock _sync = new();

    /// <summary>
    /// 实例 ID → 条目
    /// </summary>
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>
    /// 等待上限
    /// </summary>
    private readonly TimeSpan _timeout;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="options">工作流选项，提供等锁的上限</param>
    public InMemoryWorkflowInstanceLock(WorkflowOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _timeout = options.LockTimeout;
    }

    /// <summary>
    /// 当前有人持有或等待的实例数
    /// </summary>
    public int ActiveCount
    {
        get
        {
            lock (_sync)
            {
                return _entries.Count;
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask<Result<IAsyncDisposable>> AcquireAsync(string instanceId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        Entry entry;
        // 第一步：在表锁里找到或建好这个实例的条目
        lock (_sync)
        {
            // 现在没有人持有或等待这个实例的锁
            if (!_entries.TryGetValue(instanceId, out entry!))
            {
                entry = new Entry();
                _entries[instanceId] = entry;
            }

            // 先计数再等待：释放方据此判断能否回收条目
            entry.Users++;
        }

        // 第二步：在表锁之外等信号量，等待时不挡别的实例
        bool acquired;
        try
        {
            acquired = await entry.Semaphore.WaitAsync(_timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 等待被取消：没拿到锁，只退掉刚才的计数
            Leave(instanceId, entry);
            throw;
        }

        // 等到上限仍没拿到：退掉计数，返回等锁超时
        if (!acquired)
        {
            Leave(instanceId, entry);
            return new Error(WorkflowErrors.LockTimeout, WorkflowMessages.LockTimeout, MessageArguments.Of(("id", instanceId)));
        }

        // 拿到了：计数留到句柄释放时再退
        return new Release(this, instanceId, entry);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // 连同还没回收的条目一起释放
        lock (_sync)
        {
            foreach (var entry in _entries.Values)
            {
                entry.Disposed = true;
                entry.Semaphore.Dispose();
            }

            _entries.Clear();
        }
    }

    /// <summary>
    /// 持有者用完：放行下一个等待者，再退掉自己的计数
    /// </summary>
    /// <param name="instanceId">实例 ID</param>
    /// <param name="entry">取锁时用的条目</param>
    private void Exit(string instanceId, Entry entry)
    {
        // 与整把锁的释放在同一把表锁里分先后，不会去放已经释放的信号量
        lock (_sync)
        {
            // 整把锁已先释放（停止时仍有人持锁）：信号量不在了，没有谁要放行
            if (entry.Disposed)
            {
                return;
            }

            entry.Semaphore.Release();
        }

        Leave(instanceId, entry);
    }

    /// <summary>
    /// 一个使用者离开：最后一个走时回收条目
    /// </summary>
    /// <param name="instanceId">实例 ID</param>
    /// <param name="entry">取锁时用的条目</param>
    private void Leave(string instanceId, Entry entry)
    {
        // 计数与回收在同一把表锁里，不会回收别人刚拿到的条目
        lock (_sync)
        {
            entry.Users--;
            // 没有人持有或等待，且表里还是这一个条目：回收，表不随实例数增长
            if (entry.Users == 0 && _entries.TryGetValue(instanceId, out var current) && ReferenceEquals(current, entry))
            {
                _entries.Remove(instanceId);
                entry.Semaphore.Dispose();
            }
        }
    }

    /// <summary>
    /// 一个实例的信号量与使用者计数
    /// </summary>
    private sealed class Entry
    {
        /// <summary>
        /// 信号量（一次一个）
        /// </summary>
        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        /// <summary>
        /// 持有或等待的人数
        /// </summary>
        public int Users { get; set; }

        /// <summary>
        /// 信号量已随整把锁释放
        /// </summary>
        public bool Disposed { get; set; }
    }

    /// <summary>
    /// 释放句柄：释放信号量并离开
    /// </summary>
    /// <param name="owner">所属的实例锁</param>
    /// <param name="instanceId">实例 ID</param>
    /// <param name="entry">取锁时用的条目</param>
    private sealed class Release(InMemoryWorkflowInstanceLock owner, string instanceId, Entry entry) : IAsyncDisposable
    {
        /// <summary>
        /// 已释放
        /// </summary>
        private bool _released;

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            // 重复释放无害：信号量只放一次，计数只退一次
            if (_released)
            {
                return ValueTask.CompletedTask;
            }

            _released = true;
            owner.Exit(instanceId, entry);
            return ValueTask.CompletedTask;
        }
    }
}
