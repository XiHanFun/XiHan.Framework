// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text;
using XiHan.Framework.Observability.Abstractions;

namespace XiHan.Framework.Observability.Host;

/// <summary>
/// Linux 的读取路径
/// </summary>
/// <remarks>
/// 读 <c>/proc</c>、<c>/sys</c> 与 <c>pci.ids</c>，路径都相对 <paramref name="root"/>（正式运行是 <c>/</c>，测试指向夹具目录）。磁盘容量仍按 <see cref="DriveInfo"/> 读真实的挂载点
/// </remarks>
/// <param name="root">文件系统根</param>
internal sealed class LinuxHostPlatform(string root) : HostPlatform
{
    /// <summary>
    /// <c>pci.ids</c> 的常见位置
    /// </summary>
    private static readonly string[] _pciIdsPaths = ["usr/share/hwdata/pci.ids", "usr/share/misc/pci.ids", "usr/share/pci.ids"];

    /// <summary>
    /// <see cref="TimeSpan"/> 装得下的最大秒数
    /// </summary>
    /// <remarks>
    /// 运行时长超过它时读成空，不在换算时溢出
    /// </remarks>
    private const decimal MaxUptimeSeconds = long.MaxValue / TimeSpan.TicksPerSecond;

    /// <inheritdoc />
    public override ProcessorInfo ReadProcessor()
    {
        var cpuinfo = ReadText("proc/cpuinfo");
        return base.ReadProcessor() with
        {
            Name = Field(cpuinfo, "model name") ?? Field(cpuinfo, "Hardware"),
            Vendor = Field(cpuinfo, "vendor_id"),
            PhysicalCores = PhysicalCores(),
            FrequencyMhz = (ReadNumber("sys/devices/system/cpu/cpu0/cpufreq/base_frequency") ?? ReadNumber("sys/devices/system/cpu/cpu0/cpufreq/cpuinfo_max_freq")) / 1000d,
            CacheBytes = LastLevelCache(),
        };
    }

    /// <inheritdoc />
    /// <remarks>
    /// <c>/proc/stat</c> 首行：空闲含 iowait，总量是前八列之和（guest 已计入 user）
    /// </remarks>
    public override CpuTimes? ReadCpuTimes()
    {
        var line = ReadText("proc/stat")?.Split('\n').FirstOrDefault(static l => l.StartsWith("cpu ", StringComparison.Ordinal));
        // 读不到文件或没有汇总行：不给出 CPU 时间
        if (line is null)
        {
            return null;
        }

        // 依次是 user、nice、system、idle、iowait、irq、softirq、steal
        var values = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Take(8).Select(static v => ulong.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : (ulong?)null).ToList();
        // 至少要有到 idle 为止的四列，且每列都是数字
        if (values.Count < 4 || values.Any(static v => v is null))
        {
            return null;
        }

        var idle = values[3]!.Value + (values.Count > 4 ? values[4]!.Value : 0);
        return new CpuTimes(idle, values.Aggregate(0UL, static (sum, v) => sum + v!.Value));
    }

    /// <inheritdoc />
    public override MemoryInfo ReadMemory()
    {
        var meminfo = ReadText("proc/meminfo");
        long? Kilobytes(string key) => Field(meminfo, key) is { } value && long.TryParse(value.Split(' ')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var kb) ? kb * 1024 : null;
        var buffers = Kilobytes("Buffers");
        var cached = Kilobytes("Cached");
        return new MemoryInfo
        {
            TotalBytes = Kilobytes("MemTotal"),
            AvailableBytes = Kilobytes("MemAvailable"),
            FreeBytes = Kilobytes("MemFree"),
            CachedBytes = buffers is null && cached is null ? null : (buffers ?? 0) + (cached ?? 0),
        };
    }

    /// <inheritdoc />
    /// <remarks>
    /// <c>/proc/uptime</c> 的第一列（秒，十进制小数），含挂起的时间；不是这种写法或超出时长的范围为空
    /// </remarks>
    public override TimeSpan? ReadSystemUptime()
    {
        // 读不到文件：运行时长未知
        if (ReadText("proc/uptime") is not { } text)
        {
            return null;
        }

        // 第一列到第一个空格或换行为止。只认数字与小数点、按十进制读：带符号、指数、NaN 不是内核会写的，照收会得到负的时长或在换算时抛出；按二进制浮点读则 350735.47 秒会差出一个计时单位
        var end = text.AsSpan().IndexOfAny(' ', '\n');
        var seconds = end < 0 ? text.AsSpan() : text.AsSpan(0, end);
        return decimal.TryParse(seconds, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) && value <= MaxUptimeSeconds
            ? TimeSpan.FromTicks((long)(value * TimeSpan.TicksPerSecond))
            : null;
    }

    /// <inheritdoc />
    /// <remarks>
    /// 只取块设备，每个设备取第一个挂载点
    /// </remarks>
    public override IReadOnlyList<DiskInfo> ReadDisks()
    {
        var disks = new List<DiskInfo>();
        // 逐个块设备的挂载点读容量
        foreach (var mount in BlockDevices(ParseMounts(ReadText("proc/self/mounts"))))
        {
            DriveInfo drive;
            try
            {
                drive = new DriveInfo(mount.MountPoint);
            }
            catch (ArgumentException)
            {
                // 挂载点路径不被 DriveInfo 接受：跳过这一项
                continue;
            }

            // 未就绪或读不到容量的挂载点不列出
            if (Describe(drive, mount.Device, mount.FileSystem) is { } disk)
            {
                disks.Add(disk);
            }
        }

        return disks;
    }

    /// <inheritdoc />
    /// <remarks>
    /// <c>/sys/class/drm/card&lt;N&gt;/device</c>；名称与厂商名查 <c>pci.ids</c>
    /// </remarks>
    public override IReadOnlyList<GpuInfo> ReadGpus()
    {
        var drm = PathOf("sys/class/drm");
        // 没有 DRM 类目录：按没有显卡处理
        if (!Directory.Exists(drm))
        {
            return [];
        }

        var gpus = new List<GpuInfo>();
        var names = new PciIds(_pciIdsPaths.Select(PathOf));
        // 只看 card 后面全是数字的目录：card0-HDMI-A-1 这类是显卡的接口，不是显卡
        foreach (var card in Directory.EnumerateDirectories(drm).Select(Path.GetFileName).Where(static n => n is ['c', 'a', 'r', 'd', .. var rest] && rest.Length > 0 && rest.All(char.IsAsciiDigit)).Order(StringComparer.Ordinal))
        {
            var device = $"sys/class/drm/{card}/device";
            var uevent = ReadText($"{device}/uevent");
            var driver = Field(uevent, "DRIVER", '=');
            // 先取 PCI 厂商与设备 ID，再按 ID 查出可读的名称
            var (vendorId, deviceId) = PciId(Field(uevent, "PCI_ID", '='), ReadLine($"{device}/vendor"), ReadLine($"{device}/device"));
            var (vendorName, deviceName) = names.Find(vendorId, deviceId);
            gpus.Add(new GpuInfo
            {
                Name = deviceName,
                Vendor = vendorName,
                VendorId = vendorId,
                DeviceId = deviceId,
                Driver = driver,
                DriverVersion = driver is null ? null : ReadLine($"sys/module/{driver}/version"),
                MemoryBytes = ReadNumber($"{device}/mem_info_vram_total"),
                TemperatureCelsius = Temperature(device),
            });
        }

        return gpus;
    }

    /// <inheritdoc />
    /// <remarks>
    /// <c>/sys/class/dmi/id</c>；<c>board_serial</c> 只有 root 读得到
    /// </remarks>
    public override BoardInfo ReadBoard() => new()
    {
        Manufacturer = ReadLine("sys/class/dmi/id/board_vendor"),
        Product = ReadLine("sys/class/dmi/id/board_name"),
        Version = ReadLine("sys/class/dmi/id/board_version"),
        SerialNumber = ReadLine("sys/class/dmi/id/board_serial"),
        SystemManufacturer = ReadLine("sys/class/dmi/id/sys_vendor"),
        SystemProduct = ReadLine("sys/class/dmi/id/product_name"),
        BiosVendor = ReadLine("sys/class/dmi/id/bios_vendor"),
        BiosVersion = ReadLine("sys/class/dmi/id/bios_version"),
        BiosDate = ReadLine("sys/class/dmi/id/bios_date"),
    };

    /// <summary>
    /// 解析 <c>/proc/self/mounts</c>
    /// </summary>
    /// <remarks>
    /// 路径里的八进制转义（如 <c>\040</c> 表示空格）还原
    /// </remarks>
    /// <param name="text">挂载表的全文；读不到时为 <see langword="null"/></param>
    /// <returns>按原有次序的挂载项；没有内容时为空列表</returns>
    public static IReadOnlyList<MountEntry> ParseMounts(string? text)
    {
        // 读不到挂载表：当作没有挂载
        if (text is null)
        {
            return [];
        }

        var mounts = new List<MountEntry>();
        // 每行一个挂载：设备、挂载点、文件系统，后面的选项用不到
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Split(' ');
            // 不足三列的残缺行跳过
            if (fields.Length >= 3)
            {
                mounts.Add(new MountEntry(Unescape(fields[0]), Unescape(fields[1]), fields[2]));
            }
        }

        return mounts;
    }

    /// <summary>
    /// 块设备的挂载：<c>/dev/</c> 开头、不是回环设备，每个设备取第一个
    /// </summary>
    /// <param name="mounts">全部挂载项</param>
    /// <returns>每个块设备一项，按原有次序</returns>
    public static IReadOnlyList<MountEntry> BlockDevices(IReadOnlyList<MountEntry> mounts)
    {
        ArgumentNullException.ThrowIfNull(mounts);
        // 同一设备可能绑定挂载到多处，Add 返回假即已经收过
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return [.. mounts.Where(m => m.Device.StartsWith("/dev/", StringComparison.Ordinal) && !m.Device.StartsWith("/dev/loop", StringComparison.Ordinal) && seen.Add(m.Device))];
    }

    /// <summary>
    /// 还原挂载表里的八进制转义
    /// </summary>
    /// <param name="value">挂载表里的一列</param>
    /// <returns>还原后的文本</returns>
    private static string Unescape(string value)
    {
        // 没有反斜杠就没有转义，省掉逐字符处理
        if (!value.Contains('\\', StringComparison.Ordinal))
        {
            return value;
        }

        var builder = new StringBuilder(value.Length);
        // 逐字符扫描，其余字符原样保留
        for (var i = 0; i < value.Length; i++)
        {
            // 反斜杠后面正好三位八进制数字才是转义：换成一个字符，并跳过这三位
            if (value[i] == '\\' && i + 3 < value.Length && IsOctal(value[i + 1]) && IsOctal(value[i + 2]) && IsOctal(value[i + 3]))
            {
                builder.Append((char)(((value[i + 1] - '0') * 64) + ((value[i + 2] - '0') * 8) + (value[i + 3] - '0')));
                i += 3;
                continue;
            }

            builder.Append(value[i]);
        }

        return builder.ToString();

        static bool IsOctal(char c) => c is >= '0' and <= '7';
    }

    /// <summary>
    /// 规范成四位小写十六进制的 PCI 厂商与设备 ID
    /// </summary>
    /// <remarks>
    /// 先用 <c>uevent</c> 的 <c>PCI_ID</c>（如 <c>1002:73BF</c>），没有再用 <c>vendor</c> / <c>device</c> 文件（如 <c>0x1002</c>）
    /// </remarks>
    /// <param name="pciId"><c>uevent</c> 里的 <c>PCI_ID</c>；没有时为 <see langword="null"/></param>
    /// <param name="vendor"><c>vendor</c> 文件的内容；读不到时为 <see langword="null"/></param>
    /// <param name="device"><c>device</c> 文件的内容；读不到时为 <see langword="null"/></param>
    /// <returns>厂商 ID 与设备 ID；不是四位十六进制的一项为 <see langword="null"/></returns>
    private static (string? VendorId, string? DeviceId) PciId(string? pciId, string? vendor, string? device)
    {
        // 去掉 0x 前缀并转小写；不是四位十六进制的视为没有
        static string? Normalize(string? value)
        {
            var hex = value?.StartsWith("0x", StringComparison.OrdinalIgnoreCase) == true ? value[2..] : value;
            return hex is { Length: 4 } && hex.All(char.IsAsciiHexDigit) ? hex.ToLowerInvariant() : null;
        }

        // uevent 里是「厂商:设备」的写法：以它为准，不再看单独的文件
        if (pciId?.Split(':') is [var v, var d])
        {
            return (Normalize(v), Normalize(d));
        }

        return (Normalize(vendor), Normalize(device));
    }

    /// <summary>
    /// <c>/proc/cpuinfo</c> 或 <c>uevent</c> 里第一个同名字段的值
    /// </summary>
    /// <param name="text">文件全文；读不到时为 <see langword="null"/></param>
    /// <param name="key">字段名，大小写敏感</param>
    /// <param name="separator">字段名与值之间的分隔符</param>
    /// <returns>去掉首尾空白的值；没有这个字段或值为空白时为 <see langword="null"/></returns>
    private static string? Field(string? text, string key, char separator = ':')
    {
        // 文件读不到：所有字段都没有
        if (text is null)
        {
            return null;
        }

        foreach (var line in text.Split('\n'))
        {
            var index = line.IndexOf(separator, StringComparison.Ordinal);
            // 分隔符左边去掉空白后与字段名完全相同才算命中
            if (index > 0 && line.AsSpan(0, index).Trim().SequenceEqual(key))
            {
                return Readings.Clean(line[(index + 1)..]);
            }
        }

        return null;
    }

    /// <summary>
    /// 把缓存大小（如 <c>32K</c>、<c>8M</c>）换成字节数
    /// </summary>
    /// <param name="value">缓存大小的文本，非空串；读不到时为 <see langword="null"/></param>
    /// <returns>字节数；不是这种写法时为 <see langword="null"/></returns>
    private static long? Size(string? value)
    {
        // 没有大小文件：未知
        if (value is null)
        {
            return null;
        }

        // 末尾的单位字母换成倍数，没有单位即按字节计
        var multiplier = char.ToUpperInvariant(value[^1]) switch
        {
            'K' => 1024L,
            'M' => 1024L * 1024,
            'G' => 1024L * 1024 * 1024,
            _ => 1L,
        };
        var digits = multiplier == 1 ? value : value[..^1];
        return long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number * multiplier : null;
    }

    /// <summary>
    /// 物理核心数：不同的封装与核心编号组合
    /// </summary>
    /// <returns>物理核心数；读不到拓扑时为 <see langword="null"/></returns>
    private int? PhysicalCores()
    {
        var cpus = PathOf("sys/devices/system/cpu");
        // 没有 CPU 目录：物理核心数未知
        if (!Directory.Exists(cpus))
        {
            return null;
        }

        var cores = new HashSet<(long, long)>();
        // 逐个逻辑处理器收集「封装 + 核心」：同一物理核心的多个超线程在集合里只占一项
        foreach (var cpu in Directory.EnumerateDirectories(cpus).Select(Path.GetFileName).Where(static n => n is ['c', 'p', 'u', .. var rest] && rest.Length > 0 && rest.All(char.IsAsciiDigit)))
        {
            // 离线的处理器没有拓扑文件：不计入
            if (ReadNumber($"sys/devices/system/cpu/{cpu}/topology/physical_package_id") is { } package && ReadNumber($"sys/devices/system/cpu/{cpu}/topology/core_id") is { } core)
            {
                cores.Add((package, core));
            }
        }

        return cores.Count > 0 ? cores.Count : null;
    }

    /// <summary>
    /// 最后一级缓存：<c>cpu0</c> 的缓存里级别最高、不是指令缓存的那一项
    /// </summary>
    /// <remarks>
    /// 同一级有几项时取目录名按序数排在最前的那一项
    /// </remarks>
    /// <returns>缓存字节数；没有缓存信息时为 <see langword="null"/></returns>
    private long? LastLevelCache()
    {
        var caches = PathOf("sys/devices/system/cpu/cpu0/cache");
        // 没有缓存目录：未知
        if (!Directory.Exists(caches))
        {
            return null;
        }

        long? bytes = null;
        long level = 0;

        // 按目录名排序再比：目录的枚举次序随文件系统而变，同一级有两项数据缓存时不排序就取不定
        foreach (var index in Directory.EnumerateDirectories(caches, "index*").Select(Path.GetFileName).Order(StringComparer.Ordinal))
        {
            var prefix = $"sys/devices/system/cpu/cpu0/cache/{index}";
            // 级别比已记下的更高、不是指令缓存、大小也读得出来才替换
            if (ReadNumber($"{prefix}/level") is { } current && current > level && ReadLine($"{prefix}/type") != "Instruction" && Size(ReadLine($"{prefix}/size")) is { } size)
            {
                level = current;
                bytes = size;
            }
        }

        return bytes;
    }

    /// <summary>
    /// 显卡温度：<c>hwmon</c> 下第一个 <c>temp1_input</c>（毫摄氏度）
    /// </summary>
    /// <param name="device">显卡的设备目录，相对文件系统根</param>
    /// <returns>摄氏度；没有温度传感器时为 <see langword="null"/></returns>
    private double? Temperature(string device)
    {
        var hwmon = PathOf($"{device}/hwmon");
        // 驱动没有提供传感器目录
        if (!Directory.Exists(hwmon))
        {
            return null;
        }

        // 取第一个读得出数的传感器，毫摄氏度换成摄氏度
        return Directory.EnumerateDirectories(hwmon).Select(Path.GetFileName).Order(StringComparer.Ordinal)
            .Select(name => ReadNumber($"{device}/hwmon/{name}/temp1_input"))
            .FirstOrDefault(static t => t is not null) / 1000d;
    }

    /// <summary>
    /// 相对根的路径
    /// </summary>
    /// <param name="relative">以文件系统根为起点的相对路径</param>
    /// <returns>拼上文件系统根的完整路径</returns>
    private string PathOf(string relative) => Path.Combine(root, relative);

    /// <summary>
    /// 读整个文件，读不到为空
    /// </summary>
    /// <param name="relative">以文件系统根为起点的相对路径</param>
    /// <returns>文件全文；读不到时为 <see langword="null"/></returns>
    private string? ReadText(string relative)
    {
        try
        {
            return File.ReadAllText(PathOf(relative));
        }
        catch (Exception exception) when (Readings.IsUnreadable(exception))
        {
            // 文件不存在或没有权限：当作没有这项信息
            return null;
        }
    }

    /// <summary>
    /// 读文件的第一行，空白为空
    /// </summary>
    /// <param name="relative">以文件系统根为起点的相对路径</param>
    /// <returns>去掉首尾空白的第一行；读不到或为空白时为 <see langword="null"/></returns>
    private string? ReadLine(string relative) => Readings.Clean(ReadText(relative)?.Split('\n')[0]);

    /// <summary>
    /// 读一个整数文件
    /// </summary>
    /// <param name="relative">以文件系统根为起点的相对路径</param>
    /// <returns>第一行的整数；读不到或不是整数时为 <see langword="null"/></returns>
    private long? ReadNumber(string relative)
        => ReadLine(relative) is { } text && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : null;
}
