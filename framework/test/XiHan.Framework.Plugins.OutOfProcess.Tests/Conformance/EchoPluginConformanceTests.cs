// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Plugins.Conformance;
using XiHan.Framework.Plugins.OutOfProcess.Tests.Fixtures;

namespace XiHan.Framework.Plugins.OutOfProcess.Tests.Conformance;

/// <summary>
/// 示例插件 EchoPlugin 跑协议一致性套件
/// </summary>
public sealed class EchoPluginConformanceTests : PluginProtocolConformance
{
    /// <inheritdoc />
    protected override string PluginDirectory => EchoPluginHost.Directory;

    /// <inheritdoc />
    protected override IReadOnlySet<string> ExcludedOperations => new HashSet<string>(StringComparer.Ordinal) { "echoes.crash" };

    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string> SampleRequests => new Dictionary<string, string>(StringComparer.Ordinal) { ["echoes.create"] = """{"text":"conformance"}""" };

    /// <inheritdoc />
    protected override string? EnvelopeOperation => "events.list";
}
