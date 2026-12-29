// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Plugins.Protocol.Proxies;

/// <summary>
/// 把代理操作的调用交给某种载体（子进程、Wasm 实例）的运行时
/// </summary>
internal interface IPluginInvoker
{
    /// <summary>
    /// 调用插件的一个操作
    /// </summary>
    /// <remarks>
    /// 载荷与结果都是原样搬运的 JSON 字节
    /// </remarks>
    /// <param name="operation">操作 ID</param>
    /// <param name="payload">请求载荷</param>
    /// <param name="context">调用上下文</param>
    /// <returns>插件返回的载荷；失败时是宿主或插件给出的错误</returns>
    ValueTask<Result<object>> InvokeAsync(string operation, ReadOnlyMemory<byte> payload, InvocationContext context);
}
