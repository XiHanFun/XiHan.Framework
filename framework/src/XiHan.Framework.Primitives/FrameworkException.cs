// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Primitives;

/// <summary>
/// 框架异常基类，携带错误码
/// </summary>
/// <remarks>
/// 异常只用于不可恢复或编程错误；可恢复失败用 <see cref="Result"/>
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public class FrameworkException : Exception
{
    /// <summary>
    /// 创建异常
    /// </summary>
    /// <remarks>
    /// <c>innerException</c> 取 <c>null</c>
    /// </remarks>
    /// <param name="code">符合 <see cref="ErrorCode"/> 格式的错误码</param>
    /// <param name="message">面向人的说明</param>
    public FrameworkException(string code, string message)
        : this(code, message, null)
    {
    }

    /// <summary>
    /// 创建异常
    /// </summary>
    /// <param name="code">符合 <see cref="ErrorCode"/> 格式的错误码</param>
    /// <param name="message">面向人的说明</param>
    /// <param name="innerException">内部异常</param>
    public FrameworkException(string code, string message, Exception? innerException)
        : base(message, innerException)
    {
        Code = ErrorCode.Validate(code);
    }

    /// <summary>
    /// 错误码
    /// </summary>
    public string Code { get; }

    /// <summary>
    /// 转换为 <see cref="Error"/>
    /// </summary>
    /// <remarks>
    /// 内部异常若也是 <see cref="FrameworkException"/> 则成为 <see cref="Error.Inner"/>
    /// </remarks>
    /// <returns>以异常消息为说明的错误，不参与本地化</returns>
    public Error ToError() => Error.Literal(Code, Message, null, InnerException is FrameworkException inner ? inner.ToError() : null);
}
