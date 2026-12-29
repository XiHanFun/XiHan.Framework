// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Runtime.InteropServices;
using XiHan.Framework.Observability.Abstractions;

namespace XiHan.Framework.Observability.Host;

/// <summary>
/// <see cref="IHostMonitor"/> 的实现
/// </summary>
/// <remarks>
/// 处理器的静态部分、GPU 与主板首次读取后缓存；使用率与速率取采样器的最近值
/// </remarks>
internal sealed class HostMonitor : IHostMonitor
{
    /// <summary>
    /// 读取路径
    /// </summary>
    private readonly HostPlatform _platform;

    /// <summary>
    /// 采样器
    /// </summary>
    private readonly HostSampler _sampler;

    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 处理器的静态部分
    /// </summary>
    private readonly Lazy<ProcessorInfo> _processor;

    /// <summary>
    /// 显卡
    /// </summary>
    private readonly Lazy<IReadOnlyList<GpuInfo>> _gpus;

    /// <summary>
    /// 主板
    /// </summary>
    private readonly Lazy<BoardInfo> _board;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="platform">当前平台的读取路径</param>
    /// <param name="sampler">使用率与速率的后台采样器</param>
    /// <param name="clock">时钟</param>
    public HostMonitor(HostPlatform platform, HostSampler sampler, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(sampler);
        ArgumentNullException.ThrowIfNull(clock);
        _platform = platform;
        _sampler = sampler;
        _clock = clock;
        // 硬件信息不会变：第一次用到时才读，之后一直用缓存
        _processor = new Lazy<ProcessorInfo>(platform.ReadProcessor);
        _gpus = new Lazy<IReadOnlyList<GpuInfo>>(platform.ReadGpus);
        _board = new Lazy<BoardInfo>(platform.ReadBoard);
    }

    /// <inheritdoc />
    public ValueTask<RuntimeInfo> ReadRuntimeAsync(CancellationToken cancellationToken)
    {
        // 运行时信息都来自本进程与 BCL，不会阻塞，不必换线程
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(ReadRuntime());
    }

    /// <summary>
    /// 同步读运行时信息
    /// </summary>
    /// <returns>本进程与操作系统的信息；平台读不到的项为 <see langword="null"/></returns>
    private RuntimeInfo ReadRuntime()
    {
        // 进程对象只在这次读取里用，读完即释放
        using var process = Process.GetCurrentProcess();
        var now = _clock.GetUtcNow();
        // 启动时刻没有权限读时留空，由它推出的进程运行时长也随之为空
        var started = Readings.Optional(() => new DateTimeOffset(process.StartTime.ToUniversalTime(), TimeSpan.Zero));
        var uptime = _platform.ReadSystemUptime();
        return new RuntimeInfo
        {
            OsDescription = RuntimeInformation.OSDescription.Trim(),
            OsPlatform = HostPlatform.PlatformName(),
            OsVersion = Environment.OSVersion.VersionString,
            OsArchitecture = RuntimeInformation.OSArchitecture,
            Framework = RuntimeInformation.FrameworkDescription,
            RuntimeIdentifier = RuntimeInformation.RuntimeIdentifier,
            ProcessArchitecture = RuntimeInformation.ProcessArchitecture,
            MachineName = Environment.MachineName,
            UserName = Readings.Text(static () => Environment.UserName),
            Interactive = Environment.UserInteractive,
            ProcessId = Environment.ProcessId,
            ProcessName = process.ProcessName,
            ProcessStartedAt = started,
            ProcessUptime = now - started,
            SystemStartedAt = now - uptime,
            SystemUptime = uptime,
            WorkingSetBytes = Environment.WorkingSet,
            PrivateBytes = Readings.Optional(() => process.PrivateMemorySize64),
            ManagedHeapBytes = GC.GetTotalMemory(forceFullCollection: false),
            ThreadCount = Readings.Optional(() => process.Threads.Count),
            HandleCount = Readings.Optional(() => process.HandleCount),
            Gen0Collections = GC.CollectionCount(0),
            Gen1Collections = GC.CollectionCount(1),
            Gen2Collections = GC.CollectionCount(2),
            ProcessCpuUsagePercent = _sampler.ProcessCpuUsagePercent,
        };
    }

    /// <inheritdoc />
    public ValueTask<ProcessorInfo> ReadProcessorAsync(CancellationToken cancellationToken)
        => _processor.IsValueCreated
            ? ValueTask.FromResult(_processor.Value with { UsagePercent = _sampler.CpuUsagePercent })
            : Offload(() => _processor.Value with { UsagePercent = _sampler.CpuUsagePercent }, cancellationToken);

    /// <inheritdoc />
    public ValueTask<MemoryInfo> ReadMemoryAsync(CancellationToken cancellationToken) => Offload(_platform.ReadMemory, cancellationToken);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<DiskInfo>> ReadDisksAsync(CancellationToken cancellationToken) => Offload(_platform.ReadDisks, cancellationToken);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<NetworkInterfaceInfo>> ReadNetworkInterfacesAsync(CancellationToken cancellationToken)
        => Offload<IReadOnlyList<NetworkInterfaceInfo>>(() => [.. _platform.ReadNetworkInterfaces().Select(nic =>
        {
            var (receive, send) = _sampler.NetworkRate(nic.Id);
            return nic with { ReceiveBytesPerSecond = receive, SendBytesPerSecond = send };
        })], cancellationToken);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<GpuInfo>> ReadGpusAsync(CancellationToken cancellationToken)
        => _gpus.IsValueCreated ? ValueTask.FromResult(_gpus.Value) : Offload(() => _gpus.Value, cancellationToken);

    /// <inheritdoc />
    public ValueTask<BoardInfo> ReadBoardAsync(CancellationToken cancellationToken)
        => _board.IsValueCreated ? ValueTask.FromResult(_board.Value) : Offload(() => _board.Value, cancellationToken);

    /// <summary>
    /// 在线程池上执行可能阻塞的读取
    /// </summary>
    /// <remarks>
    /// 磁盘（挂起的网络盘）、网卡与首次的硬件探测可能长时间阻塞：放到线程池，调用方取消时立即不再等待；已经开始的系统调用无法中断，会在后台自行结束
    /// </remarks>
    /// <typeparam name="T">读取结果的类型</typeparam>
    /// <param name="read">可能阻塞的同步读取</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>读取的结果；取消时以取消异常结束</returns>
    private static ValueTask<T> Offload<T>(Func<T> read, CancellationToken cancellationToken)
        => new(Task.Run(read, cancellationToken).WaitAsync(cancellationToken));
}
