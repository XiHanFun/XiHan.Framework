// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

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
