// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel.Hosting;

namespace XiHan.Framework.Observability.Host;

/// <summary>
/// 使用率与速率的后台采样器
/// </summary>
/// <remarks>
/// 按间隔采 CPU 时间、进程处理器时间与网卡累计字节数，用相邻两次之差算出使用率与速率并缓存；读取只返回缓存，不阻塞（RFC-0023 的采样）。第一次采样之后、第二次之前各值为空
/// </remarks>
internal sealed partial class HostSampler : IAsyncDisposable
{
    /// <summary>
    /// 读取路径
    /// </summary>
    private readonly HostPlatform _platform;

    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 逻辑核心数
    /// </summary>
    /// <remarks>
    /// 进程使用率按它折算
    /// </remarks>
    private readonly int _logicalCores;

    /// <summary>
    /// 采样与停止的互斥
    /// </summary>
    private readonly Lock _gate = new();

    /// <summary>
    /// 上一次的原始采样
    /// </summary>
    private Snapshot? _previous;

    /// <summary>
    /// 最近一次算出的值
    /// </summary>
    private volatile Rates _rates = Rates.Empty;

    /// <summary>
    /// 按间隔采样的后台循环
    /// </summary>
    private readonly BackgroundLoop _loop;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="platform">当前平台的读取路径</param>
    /// <param name="interval">采样间隔，必须大于零</param>
    /// <param name="clock">时钟</param>
    /// <param name="loggerFactory">日志工厂</param>
    /// <param name="logicalCores">逻辑核心数，至少 1；用来把进程占用折算成百分比</param>
    public HostSampler(HostPlatform platform, TimeSpan interval, TimeProvider clock, ILoggerFactory loggerFactory, int logicalCores)
    {
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(logicalCores, 1);
        _platform = platform;
        Interval = interval;
        _clock = clock;
        _logger = loggerFactory.CreateLogger<HostSampler>();
        _logicalCores = logicalCores;
        _loop = BackgroundLoop.Periodic("observability.host.sampler", interval, SampleInCycle, clock, loggerFactory);
    }

    /// <summary>
    /// 采样间隔
    /// </summary>
    public TimeSpan Interval { get; }

    /// <summary>
    /// 系统 CPU 使用率（0–100）
    /// </summary>
    public double? CpuUsagePercent => _rates.Cpu;

    /// <summary>
    /// 进程 CPU 使用率（0–100）
    /// </summary>
    public double? ProcessCpuUsagePercent => _rates.Process;

    /// <summary>
    /// 一块网卡的收发速率（字节/秒）
    /// </summary>
    /// <remarks>
    /// 没有采到这块网卡时两项都为空
    /// </remarks>
    /// <param name="id">网卡 ID</param>
    /// <returns>接收与发送速率；还没算出来或没有这块网卡时为 <see langword="null"/></returns>
    public (double? Receive, double? Send) NetworkRate(string id)
        => _rates.Network.TryGetValue(id, out var rate) ? rate : (null, null);

    /// <summary>
    /// 采一次样，与上一次求差
    /// </summary>
    public void Sample()
    {
        // 读取与替换上一次的快照在同一把锁内：并发采样不会拿错比较的基准
        lock (_gate)
        {
            var current = new Snapshot(_clock.GetTimestamp(), _platform.ReadCpuTimes(), _platform.ReadProcessCpuTime(), _platform.ReadNetworkCounters());
            // 第一次采样没有可比的基准：只留底，从第二次起才算得出使用率
            if (_previous is { } previous)
            {
                _rates = Compute(previous, current);
            }

            _previous = current;
        }
    }

    /// <summary>
    /// 同步采第一次样，再起后台循环
    /// </summary>
    /// <remarks>
    /// 重复调用不再起第二个循环
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // 循环已经在跑：不再起第二个
        if (_loop.IsRunning)
        {
            return Task.CompletedTask;
        }

        // 先留下比较的基准，下一次采样就能算出使用率
        Sample();
        _loop.Start();
        return Task.CompletedTask;
    }

    /// <summary>
    /// 停止后台循环
    /// </summary>
    /// <remarks>
    /// 只在 <paramref name="cancellationToken"/> 内等进行中的一次采样结束；最近算出的值保留
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    public Task StopAsync(CancellationToken cancellationToken) => _loop.StopAsync(cancellationToken);

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _loop.DisposeAsync();

    /// <summary>
    /// 两次采样之差
    /// </summary>
    /// <remarks>
    /// 计数变小或总增量为零时该项为空；百分比限制在 0–100
    /// </remarks>
    /// <param name="previous">上一次的原始采样</param>
    /// <param name="current">这一次的原始采样</param>
    /// <returns>系统与进程的使用率、每块网卡的速率；算不出的项为 <see langword="null"/></returns>
    private Rates Compute(Snapshot previous, Snapshot current)
    {
        var elapsed = _clock.GetElapsedTime(previous.Timestamp, current.Timestamp);
        // 两次采样之间没有经过时间：什么速率都算不出
        if (elapsed <= TimeSpan.Zero)
        {
            return Rates.Empty;
        }

        double? cpu = null;
        // 系统 CPU：总时间有增长、空闲时间没有倒退才算，否则留空
        if (previous.Cpu is { } before && current.Cpu is { } after && after.Total > before.Total && after.Idle >= before.Idle)
        {
            // 空闲增量封顶到总增量，使用率不会算成负数
            var total = after.Total - before.Total;
            var idle = Math.Min(after.Idle - before.Idle, total);
            cpu = Percent(1d - ((double)idle / total));
        }

        // 进程 CPU：按全部逻辑核心的可用时间折算，跑满所有核心才是 100%
        var processed = current.ProcessCpu - previous.ProcessCpu;
        double? process = processed >= TimeSpan.Zero ? Percent(processed / (elapsed * _logicalCores)) : null;

        // 网卡：两次都采到的才有速率，新出现的网卡等下一次采样
        var network = new Dictionary<string, (double?, double?)>(StringComparer.Ordinal);
        // 标识由系统给出，不保证唯一：两块网卡同标识时都以先列出的那块为准，不让整次采样失败
        var earlier = new Dictionary<string, NetworkCounters>(StringComparer.Ordinal);
        foreach (var counters in previous.Network)
        {
            earlier.TryAdd(counters.Id, counters);
        }

        foreach (var counters in current.Network)
        {
            if (earlier.TryGetValue(counters.Id, out var last))
            {
                network.TryAdd(counters.Id, (PerSecond(last.Received, counters.Received, elapsed), PerSecond(last.Sent, counters.Sent, elapsed)));
            }
        }

        return new Rates(cpu, process, network);
    }

    /// <summary>
    /// 比例换成 0–100 的百分比
    /// </summary>
    /// <param name="ratio">比例，1 表示全部</param>
    /// <returns>0–100 的百分比</returns>
    private static double Percent(double ratio) => Math.Clamp(ratio * 100d, 0d, 100d);

    /// <summary>
    /// 累计值的每秒增量
    /// </summary>
    /// <remarks>
    /// 变小或读不到为空
    /// </remarks>
    /// <param name="before">上一次的累计值；读不到为 <see langword="null"/></param>
    /// <param name="after">这一次的累计值；读不到为 <see langword="null"/></param>
    /// <param name="elapsed">两次之间经过的时间，必须大于零</param>
    /// <returns>每秒增量；累计值变小或有一次读不到时为 <see langword="null"/></returns>
    private static double? PerSecond(long? before, long? after, TimeSpan elapsed)
        => before is { } b && after is { } a && a >= b ? (a - b) / elapsed.TotalSeconds : null;

    /// <summary>
    /// 循环的一个周期：采一次样
    /// </summary>
    /// <remarks>
    /// 一次采样失败记警告后继续，保留上一次算出的值
    /// </remarks>
    /// <param name="stopping">停止令牌</param>
    private ValueTask SampleInCycle(CancellationToken stopping)
    {
        try
        {
            Sample();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 只有取消继续抛出，其余异常记下来，让循环活到下一个周期
            LogSampleFailed(_logger, exception);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// 一次采样失败
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Host sampling failed; the previous usage values are kept.")]
    private static partial void LogSampleFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 一次原始采样
    /// </summary>
    /// <param name="Timestamp">时钟的时间戳</param>
    /// <param name="Cpu">系统 CPU 时间；读不到为空</param>
    /// <param name="ProcessCpu">进程处理器时间</param>
    /// <param name="Network">各网卡的累计字节数</param>
    private sealed record Snapshot(long Timestamp, CpuTimes? Cpu, TimeSpan ProcessCpu, IReadOnlyList<NetworkCounters> Network);

    /// <summary>
    /// 一组算出的值
    /// </summary>
    /// <param name="Cpu">系统 CPU 使用率</param>
    /// <param name="Process">进程 CPU 使用率</param>
    /// <param name="Network">各网卡的收发速率</param>
    private sealed record Rates(double? Cpu, double? Process, IReadOnlyDictionary<string, (double? Receive, double? Send)> Network)
    {
        /// <summary>
        /// 还没算出任何值
        /// </summary>
        public static Rates Empty { get; } = new(null, null, new Dictionary<string, (double?, double?)>(StringComparer.Ordinal));
    }
}
