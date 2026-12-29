// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Plugins.Conformance;
using XiHan.Framework.Plugins.Wasm.Tests.Fixtures;

namespace XiHan.Framework.Plugins.Wasm.Tests;

/// <summary>
/// 示例插件 EchoWasmPlugin 跑 Wasm 载体的一致性套件
/// </summary>
public sealed class EchoWasmPluginConformanceTests : WasmPluginConformance
{
    /// <inheritdoc />
    protected override string PluginDirectory => EchoWasmPluginHost.Directory;

    /// <inheritdoc />
    protected override IReadOnlySet<string> ExcludedOperations => new HashSet<string>(StringComparer.Ordinal) { "echoes.trap", "echoes.spin" };

    /// <inheritdoc />
    protected override string? TrapOperation => "echoes.trap";

    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string> SampleRequests => new Dictionary<string, string>(StringComparer.Ordinal) { ["echoes.create"] = """{"text":"conformance"}""" };
}
