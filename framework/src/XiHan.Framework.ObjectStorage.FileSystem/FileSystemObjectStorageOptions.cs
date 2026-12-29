// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using Microsoft.Extensions.Configuration;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.ObjectStorage.FileSystem;

/// <summary>
/// 文件系统对象存储选项
/// </summary>
/// <remarks>
/// 从配置节 <c>XiHan:ObjectStorage:FileSystem</c> 显式读取：<c>RootPath</c>、<c>MaxTotalBytes</c>、<c>MaxBlobBytes</c>、<c>MultipartExpiryHours</c>；命名实例（Provider <c>filesystem</c>）的设置用同样的键
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed record FileSystemObjectStorageOptions
{
    /// <summary>
    /// 配置节
    /// </summary>
    public const string ConfigurationSection = "XiHan:ObjectStorage:FileSystem";

    /// <summary>
    /// 根目录
    /// </summary>
    /// <remarks>
    /// 默认 <c>&lt;AppContext.BaseDirectory&gt;/blobs</c>。相对路径按当前目录解析，结尾的目录分隔符去掉（文件系统的根目录除外，ADR-0213）
    /// </remarks>
    public string RootPath
    {
        get => field;
        init => field = !string.IsNullOrWhiteSpace(value) ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(value)) : throw new ArgumentException("The root path must not be empty.", nameof(value));
    } = Path.Combine(AppContext.BaseDirectory, "blobs");

    /// <summary>
    /// 全部对象的总字节上限
    /// </summary>
    /// <remarks>
    /// 默认 1 GiB
    /// </remarks>
    public long MaxTotalBytes
    {
        get => field;
        init => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The total quota must be positive.");
    } = 1L << 30;

    /// <summary>
    /// 单个对象的字节上限
    /// </summary>
    /// <remarks>
    /// 默认 256 MiB
    /// </remarks>
    public long MaxBlobBytes
    {
        get => field;
        init => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The per-blob limit must be positive.");
    } = 256L << 20;

    /// <summary>
    /// 未完成的分片上传保留多久
    /// </summary>
    /// <remarks>
    /// 启动扫描时清掉更早发起的上传。默认 7 天
    /// </remarks>
    public TimeSpan MultipartExpiry
    {
        get => field;
        init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The multipart expiry must be positive.");
    } = TimeSpan.FromDays(7);

    /// <summary>
    /// 未完成的分片上传数上限
    /// </summary>
    /// <remarks>
    /// 默认 1000。暂存的分片计入总配额；上传数另设上限，压住上传目录与清单的数量。达到上限时发起新上传返回 <c>OBJECTSTORAGE_UNAVAILABLE_002</c>，完成、放弃或过期后让出名额（ADR-0184）
    /// </remarks>
    public int MaxMultipartUploads
    {
        get => field;
        init => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The multipart upload limit must be positive.");
    } = 1000;

    /// <summary>
    /// 设置键（配置节下的键与命名实例的设置共用）
    /// </summary>
    private static readonly string[] _settingKeys = ["RootPath", "MaxTotalBytes", "MaxBlobBytes", "MultipartExpiryHours", "MaxMultipartUploads"];

    /// <summary>
    /// 从配置读取
    /// </summary>
    /// <param name="configuration">宿主配置</param>
    /// <returns>存储选项；没有配置的项取缺省值</returns>
    public static FileSystemObjectStorageOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return Parse(name => configuration[$"{ConfigurationSection}:{name}"], ConfigurationSection + ":");
    }

    /// <summary>
    /// 从命名实例的设置读取（键同配置节，不区分大小写）：<c>RootPath</c> 必填，未知的键抛出
    /// </summary>
    /// <param name="settings">命名实例的设置</param>
    /// <returns>存储选项；除根目录外没有设置的项取缺省值</returns>
    public static FileSystemObjectStorageOptions FromSettings(IReadOnlyDictionary<string, string> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        // 键不区分大小写；出现不认识的键当场报错，拼错的键不会被悄悄忽略
        var lookup = new Dictionary<string, string>(settings, StringComparer.OrdinalIgnoreCase);
        if (lookup.Keys.FirstOrDefault(static key => !_settingKeys.Contains(key, StringComparer.OrdinalIgnoreCase)) is { } unknown)
        {
            throw new ArgumentException($"Unknown file system setting '{unknown}'; the known settings are {string.Join(", ", _settingKeys)}.", nameof(settings));
        }

        // 命名实例不给缺省根目录：几个实例共用一个目录会互相混入对象
        if (!lookup.TryGetValue("RootPath", out var root) || string.IsNullOrWhiteSpace(root))
        {
            throw new ArgumentException("RootPath is required for a named file system store.", nameof(settings));
        }

        return Parse(name => lookup.TryGetValue(name, out var value) ? value : null, string.Empty);
    }

    /// <summary>
    /// 按名读取各项
    /// </summary>
    /// <remarks>
    /// <paramref name="prefix"/> 只用于报错
    /// </remarks>
    /// <param name="read">按名取原始文本；没有这一项时返回 <see langword="null"/></param>
    /// <param name="prefix">报错时加在键名前面的配置路径</param>
    /// <returns>存储选项；没有给出的项保持缺省值</returns>
    private static FileSystemObjectStorageOptions Parse(Func<string, string?> read, string prefix)
    {
        var options = new FileSystemObjectStorageOptions();
        // 根目录：空白视为没有配置，保持缺省
        if (read("RootPath") is { } root && !string.IsNullOrWhiteSpace(root))
        {
            options = options with { RootPath = root };
        }

        var total = read("MaxTotalBytes");
        // 总配额：配置了就必须是正整数
        if (total is not null)
        {
            options = long.TryParse(total, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= 1
                ? options with { MaxTotalBytes = value }
                : throw new ArgumentException($"{prefix}MaxTotalBytes must be a positive integer, but was '{total}'.");
        }

        var blob = read("MaxBlobBytes");
        // 单对象上限：配置了就必须是正整数
        if (blob is not null)
        {
            options = long.TryParse(blob, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= 1
                ? options with { MaxBlobBytes = value }
                : throw new ArgumentException($"{prefix}MaxBlobBytes must be a positive integer, but was '{blob}'.");
        }

        var expiry = read("MultipartExpiryHours");
        // 分片上传的保留时长：单位小时，可以是小数
        if (expiry is not null)
        {
            // 不足一个时钟周期的与超出时长类型的都换算不出来，同样算没写对
            options = double.TryParse(expiry, NumberStyles.Float, CultureInfo.InvariantCulture, out var hours) && hours * TimeSpan.TicksPerHour is >= 1 and < long.MaxValue
                ? options with { MultipartExpiry = TimeSpan.FromTicks((long)(hours * TimeSpan.TicksPerHour)) }
                : throw new ArgumentException($"{prefix}MultipartExpiryHours must be a positive number of hours that fits a time span, but was '{expiry}'.");
        }

        var uploads = read("MaxMultipartUploads");
        // 未完成上传数的上限：配置了就必须是正整数
        if (uploads is not null)
        {
            options = int.TryParse(uploads, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= 1
                ? options with { MaxMultipartUploads = value }
                : throw new ArgumentException($"{prefix}MaxMultipartUploads must be a positive integer, but was '{uploads}'.");
        }

        return options;
    }
}
