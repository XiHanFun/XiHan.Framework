// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Serialization;

namespace XiHan.Framework.Persistence.Conformance.Fixtures;

/// <summary>
/// 套件操作的请求与响应的源生成序列化元数据
/// </summary>
[JsonSerializable(typeof(ConformanceScriptRequest))]
[JsonSerializable(typeof(ConformanceScriptResponse))]
internal sealed partial class ConformanceJsonContext : JsonSerializerContext;
