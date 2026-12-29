// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace XiHan.Framework.Cli.Packaging;

/// <summary>
/// 应用清单的序列化上下文：camelCase、不区分大小写、允许注释与尾随逗号
/// </summary>
/// <remarks>
/// 不可为空的字段写成 <c>null</c> 是解析错误；集合里的 <c>null</c> 由 <see cref="AppManifestReader.Validate"/> 核对
/// </remarks>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    RespectNullableAnnotations = true)]
[JsonSerializable(typeof(AppManifest))]
internal sealed partial class AppManifestJsonContext : JsonSerializerContext;
