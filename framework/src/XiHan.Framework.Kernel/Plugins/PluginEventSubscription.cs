// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Plugins;

/// <summary>
/// 插件握手声明的一个订阅
/// </summary>
/// <remarks>
/// <c>plugin/invocation.md</c> §4（ADR-0363）：宿主据此把主题的消息投给插件；应用按它核对插件订阅的主题（如只放行批准过的）
/// </remarks>
/// <param name="Topic">主题</param>
/// <param name="MessageType">只投递的 CloudEvents <c>type</c>；为空即主题下全部</param>
/// <param name="Mode">订阅方式：<c>competing</c> 或 <c>broadcast</c></param>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record PluginEventSubscription(string Topic, string? MessageType, string Mode);
