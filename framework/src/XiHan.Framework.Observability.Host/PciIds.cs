// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Observability.Host;

/// <summary>
/// 按 <c>pci.ids</c> 查厂商名与设备名
/// </summary>
/// <remarks>
/// 用第一个存在的文件；厂商行顶格（<c>10de  NVIDIA Corporation</c>），设备行一个制表符缩进，两个制表符的子系统行与 <c>C </c> 开头的类别段跳过。没有文件或查不到为空
/// </remarks>
/// <param name="paths">候选文件路径</param>
internal sealed class PciIds(IEnumerable<string> paths)
{
    /// <summary>
    /// 查厂商名与设备名
    /// </summary>
    /// <param name="vendorId">四位十六进制的厂商 ID；未知时为 <see langword="null"/></param>
    /// <param name="deviceId">四位十六进制的设备 ID；为 <see langword="null"/> 时只查厂商名</param>
    /// <returns>厂商名与设备名；查不到的一项为 <see langword="null"/></returns>
    public (string? Vendor, string? Device) Find(string? vendorId, string? deviceId)
    {
        // 不知道厂商 ID，或机器上没有 pci.ids：查不了
        if (vendorId is null || paths.FirstOrDefault(File.Exists) is not { } path)
        {
            return (null, null);
        }

        string? vendor = null;
        try
        {
            // 顺序扫描：先找到厂商行，再在它下面缩进的行里找设备
            foreach (var line in File.ReadLines(path))
            {
                // 空行与注释行
                if (line.Length == 0 || line[0] == '#')
                {
                    continue;
                }

                // 顶格行：一个厂商段或类别段的开头
                if (line[0] != '\t')
                {
                    // 下一个厂商或类别段：已找到的厂商下没有这个设备
                    if (vendor is not null || line.StartsWith("C ", StringComparison.Ordinal))
                    {
                        break;
                    }

                    vendor = Entry(line, vendorId);
                    continue;
                }

                // 已经在目标厂商的段里，且是一个制表符缩进的设备行：ID 相符即两个名称都有了
                if (vendor is not null && deviceId is not null && line.Length > 1 && line[1] != '\t' && Entry(line[1..], deviceId) is { } device)
                {
                    return (vendor, device);
                }
            }
        }
        catch (Exception exception) when (Readings.IsUnreadable(exception))
        {
            // 读文件途中出错：已找到的厂商名也不给出
            return (null, null);
        }

        // 段里没有这个设备时只给厂商名；厂商也没找到时两项都为空
        return (vendor, null);
    }

    /// <summary>
    /// 行首四位 ID 相符时取名称
    /// </summary>
    /// <param name="line">一行文本，去掉缩进</param>
    /// <param name="id">四位十六进制的 ID，大小写不敏感</param>
    /// <returns>名称；ID 不相符时为 <see langword="null"/></returns>
    private static string? Entry(string line, string id)
        => line.Length > 6 && line.StartsWith(id, StringComparison.OrdinalIgnoreCase) && line[4] == ' ' ? Readings.Clean(line[4..]) : null;
}
