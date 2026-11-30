// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using XiHan.Framework.Protocols.Webhooks.Storage;

namespace XiHan.Framework.Protocols.Webhooks.Inbound;

/// <summary>
/// 一次派发与调用的结果
/// </summary>
/// <param name="Result">回写进存储的处理结果</param>
/// <param name="Response">调用成功时操作的响应载荷，其余为空</param>
internal readonly record struct WebhookProcessed(WebhookProcessingResult Result, ReadOnlyMemory<byte> Response);
