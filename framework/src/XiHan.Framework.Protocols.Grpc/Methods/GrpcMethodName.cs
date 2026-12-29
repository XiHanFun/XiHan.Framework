// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.RegularExpressions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Grpc.Methods;

/// <summary>
/// 一个 gRPC 方法的名字
/// </summary>
/// <remarks>
/// 服务名与方法名，都是 protobuf 标识符（字母、数字、下划线，不以数字开头）。文本形式 <c>Service/Method</c>；完整路径 <c>/{package}.{Service}/{Method}</c>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed partial record GrpcMethodName
{
    /// <summary>
    /// 创建
    /// </summary>
    /// <remarks>
    /// 名字不合法时抛出 <see cref="ArgumentException"/>
    /// </remarks>
    /// <param name="service">服务名，protobuf 标识符</param>
    /// <param name="method">方法名，protobuf 标识符</param>
    public GrpcMethodName(string service, string method)
    {
        Service = ValidateIdentifier(service, nameof(service));
        Method = ValidateIdentifier(method, nameof(method));
    }

    /// <summary>
    /// 服务名（如 <c>Orders</c>）
    /// </summary>
    public string Service { get; }

    /// <summary>
    /// 方法名（如 <c>Create</c>）
    /// </summary>
    public string Method { get; }

    /// <summary>
    /// 解析 <c>Service/Method</c>
    /// </summary>
    /// <param name="text">形如 <c>Service/Method</c> 的文本，两侧的空白会去掉</param>
    /// <returns>解析出的方法名；写法不对时抛出参数异常</returns>
    public static GrpcMethodName Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parts = text.Split('/');
        if (parts.Length != 2)
        {
            throw new ArgumentException($"gRPC method '{text}' must be written as 'Service/Method'.", nameof(text));
        }

        return new GrpcMethodName(parts[0].Trim(), parts[1].Trim());
    }

    /// <summary>
    /// 带包名的完整服务名
    /// </summary>
    /// <remarks>
    /// <c>{package}.{Service}</c>；没有包名时就是服务名
    /// </remarks>
    /// <param name="package">protobuf 包名；没有时为 <see langword="null"/> 或空串</param>
    /// <returns>带包名的服务名</returns>
    public string FullServiceName(string? package) => string.IsNullOrEmpty(package) ? Service : package + "." + Service;

    /// <summary>
    /// HTTP/2 路径：<c>/{package}.{Service}/{Method}</c>
    /// </summary>
    /// <param name="package">protobuf 包名；没有时为 <see langword="null"/> 或空串</param>
    /// <returns>以斜杠开头的请求路径</returns>
    public string PathFor(string? package) => "/" + FullServiceName(package) + "/" + Method;

    /// <inheritdoc />
    public override string ToString() => Service + "/" + Method;

    /// <summary>
    /// 校验 protobuf 标识符
    /// </summary>
    /// <param name="value">要核对的名字</param>
    /// <param name="paramName">出错时报出的参数名</param>
    /// <returns>原样返回合法的名字</returns>
    private static string ValidateIdentifier(string value, string paramName)
    {
        ArgumentNullException.ThrowIfNull(value, paramName);
        if (!Identifier().IsMatch(value))
        {
            throw new ArgumentException($"'{value}' is not a valid protobuf identifier (letters, digits and underscores, not starting with a digit).", paramName);
        }

        return value;
    }

    /// <summary>
    /// protobuf 标识符的匹配
    /// </summary>
    /// <returns>匹配 protobuf 标识符的正则</returns>
    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*\\z")]
    private static partial Regex Identifier();
}
