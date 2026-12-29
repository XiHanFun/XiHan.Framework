// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Serialization;

namespace XiHan.Framework.Localization.Abstractions.Messages;

/// <summary>
/// 语言文件（<c>Localization/&lt;区域&gt;.json</c>）的源生成 JSON 上下文：平面的消息键 → 模板
/// </summary>
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class LocalizationJsonContext : JsonSerializerContext;
