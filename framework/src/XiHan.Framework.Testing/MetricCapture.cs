// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.Metrics;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Testing;

/// <summary>
/// 监听给定的 Meter、把测量值收进内存的收集器
/// </summary>
/// <remarks>
/// <para>
/// 创建时启动一个 <see cref="MeterListener"/>，只打开名字在 <c>meterNames</c> 里的 Meter 的仪表，释放时停止。各种数值类型的仪表都收，最多留 <see cref="Capacity"/> 条，满了丢掉最早的；可以在多个线程上同时写入与读取。
/// </para>
/// <para>
/// 仪表多是进程级的静态对象，同一进程里并行的测试记下的值也会到这里。调用 <see cref="RestrictToCurrentFlow"/> 时丢掉此前收到的，之后只收当前异步流（及由它派生的流）里记下的：仪表的回调在记录的那个线程上同步执行，读得到流过来的 <see cref="AsyncLocal{T}"/>。不随异步流传过去的记录（如另起的后台线程、不带执行上下文的测试服务器）这时就收不到
/// </para>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class MetricCapture : IDisposable
{
    /// <summary>
    /// 缺省的条数上限
    /// </summary>
    public const int DefaultCapacity = 10_000;

    /// <summary>
    /// 当前异步流绑定的收集器
    /// </summary>
    private static readonly AsyncLocal<FlowBinding?> _flow = new();

    /// <summary>
    /// 保护 <see cref="_entries"/>、<see cref="_restricted"/> 与 <see cref="_disposed"/> 的锁
    /// </summary>
    private readonly Lock _lock = new();

    /// <summary>
    /// 收到的测量值，按记录顺序
    /// </summary>
    private readonly Queue<MetricCaptureEntry> _entries = new();

    /// <summary>
    /// 要听的 Meter 的名字
    /// </summary>
    private readonly HashSet<string> _meters;

    /// <summary>
    /// 仪表监听器
    /// </summary>
    private readonly MeterListener _listener = new();

    /// <summary>
    /// 是否只收绑定了本收集器的异步流里的记录
    /// </summary>
    private bool _restricted;

    /// <summary>
    /// 是否已经释放
    /// </summary>
    private bool _disposed;

    /// <summary>
    /// 以缺省的条数上限开始监听
    /// </summary>
    /// <param name="meterNames">要听的 Meter 的名字，按序数比较，至少一个</param>
    public MetricCapture(IEnumerable<string> meterNames)
        : this(meterNames, DefaultCapacity)
    {
    }

    /// <summary>
    /// 以给定的条数上限开始监听
    /// </summary>
    /// <param name="meterNames">要听的 Meter 的名字，按序数比较，至少一个</param>
    /// <param name="capacity">最多留多少条，必须为正</param>
    public MetricCapture(IEnumerable<string> meterNames, int capacity)
    {
        ArgumentNullException.ThrowIfNull(meterNames);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _meters = new HashSet<string>(StringComparer.Ordinal);
        // 先收齐名字，空白的名字当场报出
        foreach (var name in meterNames)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name, nameof(meterNames));
            _meters.Add(name);
        }

        if (_meters.Count == 0)
        {
            throw new ArgumentException("At least one meter name is required.", nameof(meterNames));
        }

        Capacity = capacity;
        // 仪表创建时按所属 Meter 的名字决定听不听，开始监听之前就有的仪表也会过一遍
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (_meters.Contains(instrument.Meter.Name))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        // 每种数值类型各登记一个回调，都归到同一个记录方法
        _listener.SetMeasurementEventCallback<byte>((instrument, value, tags, _) => Record(instrument, value, tags));
        _listener.SetMeasurementEventCallback<short>((instrument, value, tags, _) => Record(instrument, value, tags));
        _listener.SetMeasurementEventCallback<int>((instrument, value, tags, _) => Record(instrument, value, tags));
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Record(instrument, value, tags));
        _listener.SetMeasurementEventCallback<float>((instrument, value, tags, _) => Record(instrument, value, tags));
        _listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Record(instrument, value, tags));
        _listener.SetMeasurementEventCallback<decimal>((instrument, value, tags, _) => Record(instrument, (double)value, tags));
        _listener.Start();
    }

    /// <summary>
    /// 条数上限
    /// </summary>
    public int Capacity { get; }

    /// <summary>
    /// 收到的测量值的快照，按记录顺序
    /// </summary>
    /// <remarks>
    /// 每次读取都是一份新的副本，读到之后再记下的不在里面
    /// </remarks>
    public IReadOnlyList<MetricCaptureEntry> Entries
    {
        get
        {
            lock (_lock)
            {
                return [.. _entries];
            }
        }
    }

    /// <summary>
    /// 丢掉此前收到的，此后只收当前异步流里记下的测量值
    /// </summary>
    /// <remarks>
    /// 绑定随异步流传给它派生的流，不影响调用方之外的流；同一条流可以绑定几个收集器。监听从构造开始，构造与这次调用之间并行的用例记下的分不出来自谁，所以第一次调用把此前收到的（含当前流自己记下的）全部丢掉；已经限定过的再绑一条流时不丢，那时收到的都来自绑定的流
    /// </remarks>
    public void RestrictToCurrentFlow()
    {
        _flow.Value = new FlowBinding(this, _flow.Value);
        lock (_lock)
        {
            // 已经限定过：收到的都来自绑定的流，再绑一条流不丢它们
            if (_restricted)
            {
                return;
            }

            // 清空与置位在同一把锁内：分开做的话，别的流的记录会落在两步之间留下来
            _restricted = true;
            _entries.Clear();
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// 停止监听，此后不再收；已经收到的仍可读取
    /// </remarks>
    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
        }

        _listener.Dispose();
    }

    /// <summary>
    /// 仪表的回调：按异步流过滤后记下一条
    /// </summary>
    /// <param name="instrument">产生测量值的仪表</param>
    /// <param name="value">测量值，统一换成 double</param>
    /// <param name="tags">测量值的标签</param>
    private void Record(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        // 回调在记录的线程上执行，在这里看这条流绑没绑本收集器
        var bound = FlowBinding.Binds(_flow.Value, this);

        // 同一个键给了几次时取最后一次：回调在被测组件的调用里执行，不能因为标签重复而抛出
        var copied = new Dictionary<string, object?>(tags.Length, StringComparer.Ordinal);
        foreach (var tag in tags)
        {
            copied[tag.Key] = tag.Value;
        }

        var entry = new MetricCaptureEntry { Meter = instrument.Meter.Name, Instrument = instrument.Name, Value = value, Tags = copied };
        lock (_lock)
        {
            // 释放之后正在途中的回调也不收：释放与写入在同一把锁下判定
            if (_disposed)
            {
                return;
            }

            // 限定了异步流，而这条记录来自别的流，如并行跑的另一个测试
            // 与写入在同一把锁内判定：先判定再等锁，限定时清空之后它还会放进来
            if (_restricted && !bound)
            {
                return;
            }

            // 先腾位置再放：条数任何时刻都不超过上限，丢的是最早的
            while (_entries.Count >= Capacity)
            {
                _entries.Dequeue();
            }

            _entries.Enqueue(entry);
        }
    }

    /// <summary>
    /// 一条异步流上绑定的收集器，后绑定的在前
    /// </summary>
    /// <param name="Capture">绑定的收集器</param>
    /// <param name="Next">更早绑定的</param>
    private sealed record FlowBinding(MetricCapture Capture, FlowBinding? Next)
    {
        /// <summary>
        /// 链上是否有给定的收集器
        /// </summary>
        /// <param name="binding">当前异步流上的绑定链；没有绑定时为 <see langword="null"/></param>
        /// <param name="capture">要找的收集器</param>
        /// <returns>链上有该收集器时为真</returns>
        public static bool Binds(FlowBinding? binding, MetricCapture capture)
        {
            // 同一条流可以绑定多个收集器，沿链逐个比较
            for (var current = binding; current is not null; current = current.Next)
            {
                if (ReferenceEquals(current.Capture, capture))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
