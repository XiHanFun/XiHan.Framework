// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Observability.Abstractions;

/// <summary>
/// 进程与所在主机的运行信息
/// </summary>
/// <remarks>
/// 读取不抛出、不启动外部命令（RFC-0023）；可能阻塞的系统调用（挂起的网络盘、首次的硬件探测）不占调用方的线程，调用方取消即不再等待（ADR-0161）。读不到的项为 <see langword="null"/>，不以 0 或空串顶替；使用率与速率取后台采样器最近一次的值，启动后第一个采样间隔内为空。CPU 型号与核心、GPU、主板首次读取后缓存
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface IHostMonitor
{
    /// <summary>
    /// 操作系统、.NET、进程与运行时长
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>操作系统、运行时与本进程的信息；读不到的项为 <see langword="null"/></returns>
    ValueTask<RuntimeInfo> ReadRuntimeAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 处理器与系统 CPU 使用率
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>处理器信息与最近一次采样的使用率；还没有可用的采样时使用率为 <see langword="null"/></returns>
    ValueTask<ProcessorInfo> ReadProcessorAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 物理内存
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>物理内存信息；读不到的项为 <see langword="null"/></returns>
    ValueTask<MemoryInfo> ReadMemoryAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 磁盘与挂载点
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>就绪的磁盘与挂载点；一个都读不到时为空列表</returns>
    ValueTask<IReadOnlyList<DiskInfo>> ReadDisksAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 网卡、地址与流量
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>每块网卡的地址、累计流量与最近一次采样的速率；一块都读不到时为空列表</returns>
    ValueTask<IReadOnlyList<NetworkInterfaceInfo>> ReadNetworkInterfacesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 显卡
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>显卡列表；没有显卡或平台不支持时为空列表</returns>
    ValueTask<IReadOnlyList<GpuInfo>> ReadGpusAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 主板、整机与 BIOS
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>主板、整机与 BIOS 信息；读不到的项为 <see langword="null"/></returns>
    ValueTask<BoardInfo> ReadBoardAsync(CancellationToken cancellationToken);
}
