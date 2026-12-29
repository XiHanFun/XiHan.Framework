// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Plugins.OutOfProcess.Processes;
using XiHan.Framework.Plugins.Protocol.Handshake;
using XiHan.Framework.Plugins.Protocol.V1;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Plugins.Conformance.Verification;

/// <summary>
/// 一个已握手的被测插件进程
/// </summary>
/// <param name="Process">进程</param>
/// <param name="Manifest">目录里的清单</param>
/// <param name="Response">插件写回的握手响应原文</param>
/// <param name="Handshake">核对后的握手结果</param>
internal sealed record PluginSession(PluginProcess Process, Manifest Manifest, HandshakeResponse Response, HandshakeInfo Handshake) : IAsyncDisposable
{
    /// <summary>
    /// 插件服务客户端
    /// </summary>
    public Plugin.PluginClient Client => Process.Client;

    /// <inheritdoc />
    public ValueTask DisposeAsync() => Process.DisposeAsync();
}
