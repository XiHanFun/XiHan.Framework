// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Serialization;

namespace XiHan.Framework.Cli.Migration;

/// <summary>
/// 迁移报告的序列化上下文：camelCase、缩进
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(MigrationReport))]
internal sealed partial class MigrationJsonContext : JsonSerializerContext;
