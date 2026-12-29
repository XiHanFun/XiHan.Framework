// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions.Handlers;

/// <summary>
/// 把一次投递交给处理器
/// </summary>
/// <remarks>
/// 返回失败表示投递失败，由代理重试或死信
/// </remarks>
/// <param name="delivery">这次投递，带主题、信封、尝试号与订阅方式</param>
/// <param name="cancellationToken">代理的停止信号（重放时是调用方的令牌）</param>
/// <returns>处理结果；失败时由代理决定重试、进死信或丢弃</returns>
[ApiLevel(Stability.Stable, "5.0")]
public delegate ValueTask<Result> MessageDispatch(MessageDelivery delivery, CancellationToken cancellationToken);
