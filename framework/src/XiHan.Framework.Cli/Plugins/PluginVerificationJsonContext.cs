// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Serialization;

namespace XiHan.Framework.Cli.Plugins;

/// <summary>
/// 插件核对结果的序列化上下文：camelCase、缩进
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(IReadOnlyList<PluginCaseResult>))]
internal sealed partial class PluginVerificationJsonContext : JsonSerializerContext;
