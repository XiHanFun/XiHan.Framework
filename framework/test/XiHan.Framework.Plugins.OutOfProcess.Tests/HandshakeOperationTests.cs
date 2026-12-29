// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Capabilities;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Plugins.Protocol;
using XiHan.Framework.Plugins.Protocol.Handshake;
using XiHan.Framework.Plugins.Protocol.V1;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Plugins.OutOfProcess.Tests;

/// <summary>
/// 握手声明的操作：稳定性与暴露面的名字
/// </summary>
/// <remarks>
/// 稳定性只认协议列出的五个名字（不分大小写）；不认识的暴露面不生效，但要留下记录供宿主提醒
/// </remarks>
public sealed class HandshakeOperationTests
{
    /// <summary>
    /// 声明了一个操作的进程外插件清单
    /// </summary>
    private const string ManifestJson = """
        {
          "id": "xihan.samples.operations",
          "package": "Operations",
          "version": "5.0.0-preview.1",
          "primitives": "1",
          "stability": "experimental",
          "kind": "plugin",
          "isolation": "out-of-process",
          "requires": [ { "id": "kernel.plugins", "version": "1" } ],
          "contributes": { "operations": [ "samples.ping" ] },
          "activation": [ "onStartup" ],
          "entry": "Operations"
        }
        """;

    [Theory]
    [InlineData("", Stability.Stable)]
    [InlineData("stable", Stability.Stable)]
    [InlineData("Preview", Stability.Preview)]
    [InlineData("experimental", Stability.Experimental)]
    [InlineData("internal", Stability.Internal)]
    [InlineData("DEPRECATED", Stability.Deprecated)]
    public void Stability_IsReadByName(string text, Stability expected)
        => Assert.Equal(expected, Assert.Single(Validate(text).ValueOrThrow().Operations).Contract.Stability);

    [Theory]
    [InlineData("1")]
    [InlineData("99")]
    [InlineData("-1")]
    [InlineData("stable,preview")]
    [InlineData("beta")]
    public void Stability_OtherThanAName_IsAHandshakeMismatch(string text)
    {
        var failure = Validate(text);

        Assert.Equal(PluginErrors.HandshakeMismatch, failure.Error?.Code);
        Assert.Contains($"stability '{text}' is not valid", failure.Error?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownExposures_HaveNoEffect_ButAreReported()
    {
        var info = Validate("stable", "http", "command-line", "MCP", "graphql").ValueOrThrow();

        Assert.Equal(Expose.Http | Expose.Mcp, Assert.Single(info.Operations).Contract.Expose);
        Assert.Equal(["samples.ping: command-line", "samples.ping: graphql"], info.IgnoredExposures);
        Assert.Empty(Validate("stable", "grpc", "ai", "commandline").ValueOrThrow().IgnoredExposures);
    }

    /// <summary>
    /// 用给定的稳定性与暴露面构造握手响应并核对
    /// </summary>
    /// <param name="stability">稳定性的文本</param>
    /// <param name="expose">暴露面的名字</param>
    /// <returns>核对的结果</returns>
    private static Result<HandshakeInfo> Validate(string stability, params string[] expose)
    {
        var manifest = ManifestReader.Read(ManifestJson).ValueOrThrow();
        var response = new HandshakeResponse { ProtocolVersion = PluginProtocol.Version, Primitives = 1, Manifest = ManifestJson };
        response.Operations.Add(new OperationDeclaration { Id = "samples.ping", Stability = stability, Expose = { expose } });
        return HandshakeValidator.Validate(manifest, response, 1, PluginIsolation.OutOfProcess);
    }
}
