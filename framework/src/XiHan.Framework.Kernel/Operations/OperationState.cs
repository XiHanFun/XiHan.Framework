// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

namespace XiHan.Framework.Kernel.Operations;

/// <summary>
/// 上下文里一个操作的全部状态，在其中执行另一个操作前取下、执行完放回
/// </summary>
/// <param name="Descriptor">操作描述</param>
/// <param name="Payload">原始载荷；没有为 <see langword="null"/></param>
/// <param name="PayloadSource">延迟读取的载荷来源；没有为 <see langword="null"/></param>
/// <param name="Request">解码后的请求对象；还没解码为 <see langword="null"/></param>
/// <param name="Response">响应对象；还没执行成功为 <see langword="null"/></param>
/// <param name="Progress">执行到了哪一步；还没开始为 <see langword="null"/></param>
internal readonly record struct OperationState(OperationDescriptor Descriptor, object? Payload, object? PayloadSource, object? Request, object? Response, object? Progress);
