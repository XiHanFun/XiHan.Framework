// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Grpc.Proto;

/// <summary>
/// Schema 无法映射为 protobuf，或线上数据与 Schema 不符
/// </summary>
/// <remarks>
/// 消息为英文诊断文本；适配器把它翻译为错误码与本地化文案
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class ProtoException : Exception
{
    /// <summary>
    /// 创建
    /// </summary>
    public ProtoException()
    {
    }

    /// <summary>
    /// 创建，带诊断文本
    /// </summary>
    /// <param name="message">诊断文本，指明出错的字段</param>
    public ProtoException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// 创建，带诊断文本与原因
    /// </summary>
    /// <param name="message">诊断文本，指明出错的字段</param>
    /// <param name="innerException">引起失败的原因</param>
    public ProtoException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
