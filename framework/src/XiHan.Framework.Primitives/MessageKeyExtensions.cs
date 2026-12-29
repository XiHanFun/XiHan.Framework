// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Primitives;

/// <summary>
/// 消息键常量上的本地化简写
/// </summary>
/// <remarks>
/// <c>KernelMessages.ManifestEmpty.L()</c>、<c>OrdersMessages.Placed.L(("name", name))</c>、<c>OrdersMessages.Total.L(count, amount)</c>。文案按 <see cref="MessageScope.Current"/>（调用链里是调用方区域，否则是进程默认区域）解析；没有作用域时返回键与参数的描述
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class MessageKeyExtensions
{
    /// <summary>
    /// 取当前区域的文案
    /// </summary>
    /// <param name="key">消息键</param>
    /// <returns>文案；解析不了时是消息键本身</returns>
    public static string L(this string key) => L(key, (IReadOnlyDictionary<string, object?>?)null);

    /// <summary>
    /// 取当前区域的文案，参数按名字对应 <c>{name}</c> 占位符
    /// </summary>
    /// <param name="key">消息键</param>
    /// <param name="arguments">参数名与值</param>
    /// <returns>文案；解析不了时是键与参数的描述</returns>
    public static string L(this string key, params ReadOnlySpan<(string Name, object? Value)> arguments)
        => L(key, MessageArguments.Of(arguments));

    /// <summary>
    /// 取当前区域的文案，参数按位置对应 <c>{0}</c>、<c>{1}</c> 占位符
    /// </summary>
    /// <param name="key">消息键</param>
    /// <param name="values">按位置排列的参数值</param>
    /// <returns>文案；解析不了时是键与参数的描述</returns>
    public static string L(this string key, params ReadOnlySpan<object?> values)
        => L(key, MessageArguments.Positional(values));

    /// <summary>
    /// 取当前区域的文案，参数字典同时可作为 <see cref="Error.Details"/>
    /// </summary>
    /// <param name="key">消息键</param>
    /// <param name="arguments">模板参数；模板没有占位符时可以为 <see langword="null"/></param>
    /// <returns>文案；解析不了时是键与参数的描述</returns>
    public static string L(this string key, IReadOnlyDictionary<string, object?>? arguments)
    {
        ArgumentNullException.ThrowIfNull(key);
        // 依次用当前异步流的、进程默认的作用域解析；两者都没有时把键与参数原样写出来
        return MessageScope.Current is { } scope ? scope.Resolve(key, arguments) : MessageTemplate.Describe(key, arguments);
    }
}
