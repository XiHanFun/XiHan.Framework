// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Abstractions.Serialization;

/// <summary>
/// 值的序列化
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public interface ICacheSerializer
{
    /// <summary>
    /// 序列化
    /// </summary>
    /// <typeparam name="T">值的类型</typeparam>
    /// <param name="value">要序列化的值</param>
    /// <returns>序列化后的字节</returns>
    ReadOnlyMemory<byte> Serialize<T>(T value);

    /// <summary>
    /// 反序列化
    /// </summary>
    /// <remarks>
    /// 数据不能还原为 <typeparamref name="T"/> 时抛出 <see cref="InvalidOperationException"/>
    /// </remarks>
    /// <typeparam name="T">值的类型</typeparam>
    /// <param name="data">序列化后的字节</param>
    /// <returns>还原出的值</returns>
    T Deserialize<T>(ReadOnlyMemory<byte> data);
}
