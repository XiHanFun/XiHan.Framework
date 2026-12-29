// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Buffers.Binary;

namespace XiHan.Framework.Caching.Redis;

/// <summary>
/// 值的线上编码
/// </summary>
/// <remarks>
/// 1 字节头（0 绝对、1 滑动），滑动时跟 8 字节窗口毫秒数（小端），其后是载荷
/// </remarks>
internal static class RedisValueCodec
{
    /// <summary>
    /// 头部标记：绝对过期，后面直接是载荷
    /// </summary>
    private const byte Absolute = 0;

    /// <summary>
    /// 头部标记：滑动过期，后面先是 8 字节窗口毫秒数，再是载荷
    /// </summary>
    private const byte Sliding = 1;

    /// <summary>
    /// 编码
    /// </summary>
    /// <remarks>
    /// 给载荷加上头部；<paramref name="sliding"/> 不为 <see langword="null"/> 时一并写入窗口
    /// </remarks>
    /// <param name="payload">值的字节</param>
    /// <param name="sliding">滑动窗口；<see langword="null"/> 表示不滑动</param>
    /// <returns>加好头部的字节，直接写进 Redis</returns>
    public static byte[] Encode(ReadOnlyMemory<byte> payload, TimeSpan? sliding)
    {
        // 不滑动：1 字节标记加载荷
        if (sliding is null)
        {
            var absolute = new byte[1 + payload.Length];
            absolute[0] = Absolute;
            payload.Span.CopyTo(absolute.AsSpan(1));
            return absolute;
        }

        // 滑动：1 字节标记、8 字节小端的窗口毫秒数，再加载荷；不足 1 毫秒按 1 毫秒存，存成 0 会让第一次读取就把键删掉
        var encoded = new byte[1 + sizeof(long) + payload.Length];
        encoded[0] = Sliding;
        BinaryPrimitives.WriteInt64LittleEndian(encoded.AsSpan(1), Math.Max(1, (long)sliding.Value.TotalMilliseconds));
        payload.Span.CopyTo(encoded.AsSpan(1 + sizeof(long)));
        return encoded;
    }

    /// <summary>
    /// 只看头部：头部字节数与滑动窗口
    /// </summary>
    /// <remarks>
    /// <paramref name="head"/> 至少是值的前 9 个字节（值更短时是整个值）；不是本 Provider 写入的格式抛出 <see cref="InvalidOperationException"/>
    /// </remarks>
    /// <param name="head">值开头的字节</param>
    /// <returns>头部占的字节数，以及滑动窗口；不滑动时窗口为 <see langword="null"/></returns>
    public static (int HeaderLength, TimeSpan? Sliding) Header(byte[] head)
    {
        ArgumentNullException.ThrowIfNull(head);
        // 第一个字节是标记；滑动的还要有完整的 8 字节窗口，其他情况都不是本 Provider 写的
        return head.Length switch
        {
            > 0 when head[0] == Absolute => (1, null),
            >= 1 + sizeof(long) when head[0] == Sliding => (1 + sizeof(long), TimeSpan.FromMilliseconds(BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(1)))),
            _ => throw new InvalidOperationException("The Redis cache value has an invalid header and was not written in this provider's format."),
        };
    }

    /// <summary>
    /// 解码
    /// </summary>
    /// <remarks>
    /// 按头部拆出载荷与滑动窗口；不是本 Provider 写入的格式抛出 <see cref="InvalidOperationException"/>
    /// </remarks>
    /// <param name="encoded">从 Redis 读出的完整的值</param>
    /// <returns>去掉头部的载荷，以及滑动窗口；不滑动时窗口为 <see langword="null"/></returns>
    public static (ReadOnlyMemory<byte> Payload, TimeSpan? Sliding) Decode(byte[] encoded)
    {
        ArgumentNullException.ThrowIfNull(encoded);
        // 本 Provider 写的值至少有 1 字节标记，空值不是它写的
        if (encoded.Length == 0)
        {
            throw new InvalidOperationException("The Redis cache value is empty and was not written in this provider's format.");
        }

        // 头部字节决定布局；滑动过期的值至少要容得下 8 字节窗口，否则按损坏处理而不是静默当作绝对过期
        return encoded[0] switch
        {
            Absolute => (new ReadOnlyMemory<byte>(encoded, 1, encoded.Length - 1), null),
            Sliding when encoded.Length >= 1 + sizeof(long) => (
                new ReadOnlyMemory<byte>(encoded, 1 + sizeof(long), encoded.Length - 1 - sizeof(long)),
                TimeSpan.FromMilliseconds(BinaryPrimitives.ReadInt64LittleEndian(encoded.AsSpan(1)))),
            _ => throw new InvalidOperationException("The Redis cache value has an invalid header and was not written in this provider's format."),
        };
    }
}
