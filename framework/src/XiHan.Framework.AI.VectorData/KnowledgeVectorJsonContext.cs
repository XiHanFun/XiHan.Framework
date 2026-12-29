// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Serialization;

namespace XiHan.Framework.AI.VectorData;

/// <summary>
/// 元数据字典的序列化上下文
/// </summary>
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class KnowledgeVectorJsonContext : JsonSerializerContext;
