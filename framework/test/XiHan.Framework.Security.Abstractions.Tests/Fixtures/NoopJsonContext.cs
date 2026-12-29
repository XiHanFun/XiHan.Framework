// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Serialization;

namespace XiHan.Framework.Security.Abstractions.Tests.Fixtures;

/// <summary>
/// 空请求与空响应的源生成序列化上下文
/// </summary>
[JsonSerializable(typeof(NoopRequest))]
[JsonSerializable(typeof(NoopResponse))]
internal sealed partial class NoopJsonContext : JsonSerializerContext;
