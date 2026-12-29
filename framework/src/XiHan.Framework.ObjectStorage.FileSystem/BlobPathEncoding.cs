// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text;
using XiHan.Framework.ObjectStorage.Abstractions.Keys;

namespace XiHan.Framework.ObjectStorage.FileSystem;

/// <summary>
/// 键的段与文件名之间的可逆编码
/// </summary>
/// <remarks>
/// 键区分大小写而常见文件系统（Windows、macOS 默认）不区分，所以大写字母、非 ASCII、<c>%</c>、Windows 保留字符、保留设备名（首个点之前是设备名的段，ADR-0213）与结尾的点都按 UTF-8 字节百分号编码；小写字母、数字与 <c>._-</c> 原样保留，常见的键在目录里仍可读
/// </remarks>
internal static class BlobPathEncoding
{
    /// <summary>
    /// Windows 保留的设备名（不区分大小写）
    /// </summary>
    /// <remarks>
    /// 作为文件名会失败，必须编码。带上标数字的 <c>COM¹</c> 等与带 <c>$</c> 的 <c>CONIN$</c> 等含非安全字符，本来就会编码
    /// </remarks>
    private static readonly HashSet<string> _reservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "con", "prn", "aux", "nul",
        "com0", "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt0", "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9",
    };

    /// <summary>
    /// 键 → 相对路径（各段编码后以目录分隔符连接）
    /// </summary>
    /// <param name="key">对象键</param>
    /// <returns>相对路径，不以分隔符开头</returns>
    public static string ToRelativePath(BlobKey key) => string.Join(Path.DirectorySeparatorChar, key.Value.Split(BlobKey.Separator).Select(EncodeSegment));

    /// <summary>
    /// 相对路径 → 键文本（各段解码后以 <c>/</c> 连接）
    /// </summary>
    /// <param name="relativePath">相对容器目录的路径</param>
    /// <returns>键文本；不保证合乎键文法，由调用方校验</returns>
    public static string ToKey(string relativePath) => string.Join(BlobKey.Separator, relativePath.Split(Path.DirectorySeparatorChar).Select(DecodeSegment));

    /// <summary>
    /// 编码一段
    /// </summary>
    /// <param name="segment">键的一段，不含分隔符</param>
    /// <returns>可以直接当文件名或目录名的文本</returns>
    public static string EncodeSegment(string segment)
    {
        // Windows 只看首个点之前：NUL.tar.gz 与 NUL 等价，不能只去掉最后一个扩展名再比。编码首字符即可打破匹配；结尾的点在 Windows 上会被去掉，也要编码
        var dot = segment.IndexOf('.', StringComparison.Ordinal);
        var escapeFirst = _reservedNames.Contains(dot < 0 ? segment : segment[..dot]);
        var builder = new StringBuilder(segment.Length + 8);
        // 一个 Rune 的 UTF-8 最多 4 个字节
        Span<byte> utf8 = stackalloc byte[4];
        for (var index = 0; index < segment.Length; index++)
        {
            var character = segment[index];
            var last = index == segment.Length - 1;
            // 安全字符原样保留；例外是设备名的首字符与结尾的点，它们也要编码
            if (IsSafe(character) && !(escapeFirst && index == 0) && !(last && character == '.'))
            {
                builder.Append(character);
                continue;
            }

            // 代理对合成一个 Rune 再取 UTF-8 字节
            var rune = char.IsHighSurrogate(character) && index + 1 < segment.Length && char.IsLowSurrogate(segment[index + 1])
                ? new Rune(character, segment[++index])
                : new Rune(character);
            var length = rune.EncodeToUtf8(utf8);
            // 每个字节写成 %XX，十六进制用大写，同一个键只有一种编码结果
            for (var offset = 0; offset < length; offset++)
            {
                builder.Append('%').Append(utf8[offset].ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// 解码一段
    /// </summary>
    /// <remarks>
    /// <c>%XX</c> 序列还原为 UTF-8 字节；不是本编码产生的名字（外部放入的文件）原样返回
    /// </remarks>
    /// <param name="name">文件名或目录名</param>
    /// <returns>解码后的键段</returns>
    public static string DecodeSegment(string name)
    {
        // 没有百分号：不含编码过的字符，名字就是键段本身
        if (!name.Contains('%', StringComparison.Ordinal))
        {
            return name;
        }

        // 先还原成字节再整体按 UTF-8 解码：一个字符可能由连续几个 %XX 组成
        var bytes = new List<byte>(name.Length);
        for (var index = 0; index < name.Length; index++)
        {
            // 百分号后面跟着两位十六进制才是编码；不完整或不是十六进制的按普通字符处理
            if (name[index] == '%' && index + 2 < name.Length && byte.TryParse(name.AsSpan(index + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
            {
                bytes.Add(value);
                index += 2;
                continue;
            }

            // 代理对要两个字符一起转，拆开的每一半都不是合法的字符
            var width = index + 1 < name.Length && char.IsSurrogatePair(name[index], name[index + 1]) ? 2 : 1;
            bytes.AddRange(Encoding.UTF8.GetBytes(name.Substring(index, width)));
            index += width - 1;
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    /// <summary>
    /// 原样保留的字符：小写字母、数字、<c>.</c>、<c>_</c>、<c>-</c>
    /// </summary>
    /// <param name="character">要判定的字符</param>
    /// <returns>可以原样写进文件名为真；大写字母为假，避免不区分大小写的文件系统把两个键并成一个</returns>
    private static bool IsSafe(char character) => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character is '.' or '_' or '-';
}
