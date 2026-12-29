// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.RegularExpressions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.ObjectStorage.Abstractions.Stores;

/// <summary>
/// 一个命名存储实例的定义
/// </summary>
/// <remarks>
/// 名字（<c>^[a-z0-9][a-z0-9-]{0,63}$</c>）、Provider 名（如 <c>filesystem</c>、<c>s3</c>，不区分大小写）与 Provider 的设置。设置的键与该 Provider 配置节下的键相同（如 S3 的 <c>ServiceUrl</c>、<c>AccessKey</c>，文件系统的 <c>RootPath</c>），不区分大小写；可以来自配置，也可以来自应用自己的存储（运行时登记）
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed partial record BlobStoreDefinition
{
    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="name">实例名</param>
    /// <param name="provider">Provider 名</param>
    /// <param name="settings">Provider 的设置</param>
    public BlobStoreDefinition(string name, string provider, IReadOnlyDictionary<string, string> settings)
    {
        // 实例名不合法是编程错误，直接抛出
        Name = IsValidName(name) ? name : throw new ArgumentException($"Blob store name '{name}' is invalid: it must be 1 to 64 lowercase letters, digits or hyphens, starting with a letter or digit.", nameof(name));
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentNullException.ThrowIfNull(settings);
        Provider = provider;
        // 复制一份设置，键不区分大小写：之后外面再改传入的字典不影响这个定义
        var copy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in settings)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key, nameof(settings));
            copy[key] = value ?? throw new ArgumentException($"Setting '{key}' must not be null.", nameof(settings));
        }

        Settings = copy;
    }

    /// <summary>
    /// 实例名
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Provider 名
    /// </summary>
    public string Provider { get; }

    /// <summary>
    /// Provider 的设置（键不区分大小写）
    /// </summary>
    public IReadOnlyDictionary<string, string> Settings { get; }

    /// <summary>
    /// 实例名是否合法
    /// </summary>
    /// <param name="name">实例名；为 <see langword="null"/> 时不合法</param>
    /// <returns>1 到 64 个小写字母、数字或连字符，且以字母或数字开头为真</returns>
    public static bool IsValidName(string? name) => name is not null && NamePattern().IsMatch(name);

    /// <summary>
    /// 是否与另一个定义描述同一个实例
    /// </summary>
    /// <remarks>
    /// Provider 名（不区分大小写）与设置（键不区分大小写、值区分）完全相同
    /// </remarks>
    /// <param name="other">要比较的另一个定义</param>
    /// <returns>实例名、Provider 名与全部设置都相同为真</returns>
    public bool Describes(BlobStoreDefinition other)
    {
        ArgumentNullException.ThrowIfNull(other);
        // 设置个数相同且逐项相等，才说明没有多出或缺少的键
        return string.Equals(Name, other.Name, StringComparison.Ordinal)
            && string.Equals(Provider, other.Provider, StringComparison.OrdinalIgnoreCase)
            && Settings.Count == other.Settings.Count
            && Settings.All(pair => other.Settings.TryGetValue(pair.Key, out var value) && string.Equals(pair.Value, value, StringComparison.Ordinal));
    }

    /// <summary>
    /// 实例名的匹配
    /// </summary>
    /// <returns>匹配实例名的正则</returns>
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}\\z")]
    private static partial Regex NamePattern();
}
