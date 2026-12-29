// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Localization.Abstractions.Messages;

/// <summary>
/// 在调用上下文上直接取当前语言文案的便捷入口
/// </summary>
/// <remarks>
/// <c>context.Localize(OrdersMessages.Placed, MessageArguments.Of(("name", name)))</c>。区域来自上下文的 Baggage，本地化器来自上下文的服务作用域；没有装配本地化时返回键与参数的描述
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class InvocationContextLocalizationExtensions
{
    /// <summary>
    /// 按上下文里的区域解析消息键
    /// </summary>
    /// <remarks>
    /// <c>arguments</c> 取 <c>null</c>
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <param name="key">消息键</param>
    /// <returns>调用方语言的文案；没有装配本地化或没有模板时为键的描述</returns>
    public static string Localize(this InvocationContext context, string key)
        => Localize(context, key, null);

    /// <summary>
    /// 按上下文里的区域解析消息键
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <param name="key">消息键</param>
    /// <param name="arguments">占位符的值；没有参数时为 <see langword="null"/></param>
    /// <returns>调用方语言的文案；没有装配本地化或没有模板时为键与参数的描述</returns>
    public static string Localize(this InvocationContext context, string key, IReadOnlyDictionary<string, object?>? arguments)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(key);
        // 本地化是可选能力：没有装配时不报错，退回键与参数的描述，让调用方代码在 Minimal 组合下也能运行
        return context.Services.GetService<IMessageLocalizer>() is { } localizer
            ? localizer.Localize(key, context, arguments)
            : MessageTemplate.Describe(key, arguments);
    }

    /// <summary>
    /// 按上下文里的区域翻译错误
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <param name="failure">要翻译的错误</param>
    /// <returns>调用方语言的文案；没有装配本地化时为错误自带的消息</returns>
    public static string Localize(this InvocationContext context, Error failure)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(failure);
        return context.Services.GetService<IMessageLocalizer>() is { } localizer
            ? localizer.Localize(failure, context)
            : failure.Message;
    }
}
