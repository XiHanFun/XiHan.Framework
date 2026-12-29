// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using XiHan.Framework.Observability.Abstractions;

namespace XiHan.Framework.Observability.Host;

/// <summary>
/// 一个平台的读取路径
/// </summary>
/// <remarks>
/// 本类只用 BCL：处理器只有架构与逻辑核心，没有 CPU 时间、内存、GPU 与主板；磁盘按 <see cref="DriveInfo"/>，网卡按 <see cref="NetworkInterface"/>。Linux 与 Windows 的子类覆盖各自读得到的部分（RFC-0023 的平台读取路径）
/// </remarks>
internal class HostPlatform
{
    /// <summary>
    /// 按当前操作系统选择读取路径
    /// </summary>
    /// <returns>当前操作系统的读取路径；不是 Windows 或 Linux 时为只用 BCL 的通用实现</returns>
    public static HostPlatform Create()
    {
        // Windows 有注册表与 kernel32 可读，单独一套实现
        if (OperatingSystem.IsWindows())
        {
            return new WindowsHostPlatform();
        }

        // Linux 从根目录读 /proc 与 /sys；其他系统只给 BCL 读得到的项
        return OperatingSystem.IsLinux() ? new LinuxHostPlatform("/") : new HostPlatform();
    }

    /// <summary>
    /// 平台名
    /// </summary>
    /// <returns><c>windows</c>、<c>linux</c>、<c>macos</c>、<c>freebsd</c> 之一，其他系统为 <c>other</c></returns>
    public static string PlatformName()
    {
        // 按操作系统逐个判断，都不是时归为 other
        if (OperatingSystem.IsWindows())
        {
            return "windows";
        }

        if (OperatingSystem.IsLinux())
        {
            return "linux";
        }

        if (OperatingSystem.IsMacOS())
        {
            return "macos";
        }

        return OperatingSystem.IsFreeBSD() ? "freebsd" : "other";
    }

    /// <summary>
    /// 处理器的静态信息
    /// </summary>
    /// <returns>架构与逻辑核心数；型号、频率等由具体平台补充</returns>
    public virtual ProcessorInfo ReadProcessor() => new()
    {
        Architecture = RuntimeInformation.OSArchitecture,
        LogicalCores = Environment.ProcessorCount,
    };

    /// <summary>
    /// 系统 CPU 的累计时间
    /// </summary>
    /// <returns>累计的空闲与总时间；平台不支持时为 <see langword="null"/></returns>
    public virtual CpuTimes? ReadCpuTimes() => null;

    /// <summary>
    /// 本进程的累计处理器时间
    /// </summary>
    /// <returns>本进程自启动以来占用的处理器时间</returns>
    public virtual TimeSpan ReadProcessCpuTime() => Environment.CpuUsage.TotalTime;

    /// <summary>
    /// 物理内存
    /// </summary>
    /// <returns>物理内存信息；通用实现的各项都是 <see langword="null"/></returns>
    public virtual MemoryInfo ReadMemory() => new();

    /// <summary>
    /// 系统运行时长
    /// </summary>
    /// <returns>系统启动至今的时长；平台读不到时为 <see langword="null"/></returns>
    public virtual TimeSpan? ReadSystemUptime() => TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>
    /// 磁盘
    /// </summary>
    /// <remarks>
    /// 就绪的固定、可移动与网络盘
    /// </remarks>
    /// <returns>磁盘列表；一个都读不到时为空列表</returns>
    public virtual IReadOnlyList<DiskInfo> ReadDisks()
    {
        DriveInfo[] drives;
        try
        {
            drives = DriveInfo.GetDrives();
        }
        catch (Exception exception) when (Readings.IsUnreadable(exception))
        {
            // 连盘符都列不出来：当作没有磁盘，不让整次读取失败
            return [];
        }

        var disks = new List<DiskInfo>();
        // 光驱、内存盘等类型不列；未就绪或读不到容量的由 Describe 返回空跳过
        foreach (var drive in drives)
        {
            if (drive.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Network && Describe(drive, device: null, format: null) is { } disk)
            {
                disks.Add(disk);
            }
        }

        return disks;
    }

    /// <summary>
    /// 显卡
    /// </summary>
    /// <returns>显卡列表；通用实现为空列表</returns>
    public virtual IReadOnlyList<GpuInfo> ReadGpus() => [];

    /// <summary>
    /// 主板、整机与 BIOS
    /// </summary>
    /// <returns>主板、整机与 BIOS 信息；通用实现的各项都是 <see langword="null"/></returns>
    public virtual BoardInfo ReadBoard() => new();

    /// <summary>
    /// 网卡、地址与累计流量
    /// </summary>
    /// <remarks>
    /// 不含速率，速率由采样器补上
    /// </remarks>
    /// <returns>网卡列表；一块都读不到时为空列表</returns>
    public virtual IReadOnlyList<NetworkInterfaceInfo> ReadNetworkInterfaces()
        => [.. Interfaces().Select(static nic => Describe(nic)).OfType<NetworkInterfaceInfo>()];

    /// <summary>
    /// 每块网卡的累计收发字节数
    /// </summary>
    /// <returns>每块网卡一项；读不到统计的网卡收发字节数为 <see langword="null"/></returns>
    public virtual IReadOnlyList<NetworkCounters> ReadNetworkCounters()
        => [.. Interfaces().Select(static nic => Statistics(nic) is { } statistics
            ? new NetworkCounters(nic.Id, Readings.Optional(() => statistics.BytesReceived), Readings.Optional(() => statistics.BytesSent))
            : new NetworkCounters(nic.Id, null, null))];

    /// <summary>
    /// 一个挂载点的容量
    /// </summary>
    /// <remarks>
    /// 未就绪或读不到容量为 <see langword="null"/>
    /// </remarks>
    /// <param name="drive">挂载点或盘符</param>
    /// <param name="device">设备路径；平台没有时为 <see langword="null"/></param>
    /// <param name="format">文件系统；为 <see langword="null"/> 时向系统读取</param>
    /// <returns>容量信息；未就绪或读不到容量时为 <see langword="null"/></returns>
    protected static DiskInfo? Describe(DriveInfo drive, string? device, string? format)
    {
        ArgumentNullException.ThrowIfNull(drive);
        try
        {
            // 没插介质的盘或容量为零的虚拟文件系统：不算磁盘
            if (!drive.IsReady || drive.TotalSize <= 0)
            {
                return null;
            }

            return new DiskInfo
            {
                Name = drive.Name,
                Device = device,
                // Unix 上卷标就是挂载点本身，不是真正的卷标
                Label = OperatingSystem.IsWindows() ? Readings.Text(() => drive.VolumeLabel) : null,
                Format = format ?? Readings.Text(() => drive.DriveFormat),
                Type = drive.DriveType,
                TotalBytes = drive.TotalSize,
                FreeBytes = drive.TotalFreeSpace,
                AvailableBytes = drive.AvailableFreeSpace,
            };
        }
        catch (Exception exception) when (Readings.IsUnreadable(exception))
        {
            // 查询途中被拔出或没有权限：跳过这个挂载点
            return null;
        }
    }

    /// <summary>
    /// 全部网卡
    /// </summary>
    /// <returns>全部网卡；列不出来时为空数组</returns>
    private static NetworkInterface[] Interfaces()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (Exception exception) when (Readings.IsUnreadable(exception))
        {
            // 平台不支持或系统调用失败：当作没有网卡
            return [];
        }
    }

    /// <summary>
    /// 网卡的收发统计
    /// </summary>
    /// <param name="nic">网卡</param>
    /// <returns>收发统计；读不到时为 <see langword="null"/></returns>
    private static IPInterfaceStatistics? Statistics(NetworkInterface nic)
    {
        try
        {
            return nic.GetIPStatistics();
        }
        catch (Exception exception) when (Readings.IsUnreadable(exception))
        {
            // 读不到统计：只影响流量各项，网卡仍然列出
            return null;
        }
    }

    /// <summary>
    /// 网卡的 IP 配置
    /// </summary>
    /// <param name="nic">网卡</param>
    /// <returns>IP 配置；读不到时为 <see langword="null"/></returns>
    private static IPInterfaceProperties? Properties(NetworkInterface nic)
    {
        try
        {
            return nic.GetIPProperties();
        }
        catch (Exception exception) when (Readings.IsUnreadable(exception))
        {
            // 读不到 IP 配置：只影响地址、网关与 DNS，网卡仍然列出
            return null;
        }
    }

    /// <summary>
    /// 描述一块网卡
    /// </summary>
    /// <remarks>
    /// 连 ID 与名称都读不到时为 <see langword="null"/>
    /// </remarks>
    /// <param name="nic">网卡</param>
    /// <returns>网卡信息，不含速率；连 ID 与名称都读不到时为 <see langword="null"/></returns>
    private static NetworkInterfaceInfo? Describe(NetworkInterface nic)
    {
        try
        {
            // 先取 IP 配置与统计，两者各自可能缺失，缺哪部分就留空哪部分
            var properties = Properties(nic);
            var statistics = Statistics(nic);
            IReadOnlyList<UnicastIPAddressInformation> unicast = properties is null ? [] : Addresses(() => properties.UnicastAddresses, static a => a);
            return new NetworkInterfaceInfo
            {
                Id = nic.Id,
                Name = nic.Name,
                Description = Readings.Text(() => nic.Description),
                Type = Readings.Optional(() => nic.NetworkInterfaceType) ?? NetworkInterfaceType.Unknown,
                Status = Readings.Optional(() => nic.OperationalStatus) ?? OperationalStatus.Unknown,
                // 有的系统用负数表示速率未知：只收非负值
                SpeedBitsPerSecond = Readings.Optional(() => nic.Speed) is >= 0 and var speed ? speed : null,
                PhysicalAddress = PhysicalAddressOf(nic),
                IPv4Addresses = [.. unicast.Where(static a => a.Address.AddressFamily == AddressFamily.InterNetwork).Select(WithPrefix)],
                IPv6Addresses = [.. unicast.Where(static a => a.Address.AddressFamily == AddressFamily.InterNetworkV6).Select(WithPrefix)],
                Gateways = properties is null ? [] : Addresses(() => properties.GatewayAddresses, static g => g.Address.ToString()),
                DnsServers = properties is null ? [] : Addresses(() => properties.DnsAddresses, static d => d.ToString()),
                BytesReceived = statistics is null ? null : Readings.Optional(() => statistics.BytesReceived),
                BytesSent = statistics is null ? null : Readings.Optional(() => statistics.BytesSent),
                PacketsReceived = statistics is null ? null : Readings.Optional(() => statistics.UnicastPacketsReceived + statistics.NonUnicastPacketsReceived),
                // Linux 的发送统计不分单播与非单播，单播一项即总包数
                PacketsSent = statistics is null ? null : Readings.Optional(() => OperatingSystem.IsLinux() ? statistics.UnicastPacketsSent : statistics.UnicastPacketsSent + statistics.NonUnicastPacketsSent),
            };
        }
        catch (Exception exception) when (Readings.IsUnreadable(exception))
        {
            // 只有 ID 与名称没有单独容错，走到这里即网卡无法识别
            return null;
        }
    }

    /// <summary>
    /// 读一组地址，平台不支持时为空列表
    /// </summary>
    /// <typeparam name="TSource">系统给出的地址类型</typeparam>
    /// <typeparam name="TResult">转换后的类型</typeparam>
    /// <param name="read">读取系统里的地址集合</param>
    /// <param name="select">把一个地址转换成结果</param>
    /// <returns>转换后的列表；读不到时为空列表</returns>
    private static IReadOnlyList<TResult> Addresses<TSource, TResult>(Func<IEnumerable<TSource>> read, Func<TSource, TResult> select)
    {
        try
        {
            return [.. read().Select(select)];
        }
        catch (Exception exception) when (Readings.IsUnreadable(exception))
        {
            // 这一组地址读不到：给空列表，不影响其他组
            return [];
        }
    }

    /// <summary>
    /// 冒号分隔的物理地址
    /// </summary>
    /// <param name="nic">网卡</param>
    /// <returns>如 <c>00:1A:2B:3C:4D:5E</c>；读不到或网卡没有物理地址时为 <see langword="null"/></returns>
    private static string? PhysicalAddressOf(NetworkInterface nic)
    {
        byte[] bytes;
        try
        {
            bytes = nic.GetPhysicalAddress().GetAddressBytes();
        }
        catch (Exception exception) when (Readings.IsUnreadable(exception))
        {
            // 读不到物理地址：只影响这一项
            return null;
        }

        // 回环等虚拟网卡的物理地址长度为零，按没有处理
        return bytes.Length > 0 ? string.Join(':', bytes.Select(static b => b.ToString("X2", CultureInfo.InvariantCulture))) : null;
    }

    /// <summary>
    /// 地址加上前缀长度
    /// </summary>
    /// <remarks>
    /// 平台读不到前缀长度时只给地址
    /// </remarks>
    /// <param name="address">单播地址</param>
    /// <returns><c>地址/前缀长度</c>；读不到前缀长度时只有地址</returns>
    private static string WithPrefix(UnicastIPAddressInformation address)
        => Readings.Optional(() => address.PrefixLength) is { } prefix ? $"{address.Address}/{prefix.ToString(CultureInfo.InvariantCulture)}" : address.Address.ToString();
}
