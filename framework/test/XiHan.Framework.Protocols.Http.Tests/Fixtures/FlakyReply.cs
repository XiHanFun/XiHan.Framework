// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Serialization;

namespace XiHan.Framework.Protocols.Http.Tests.Fixtures;

/// <summary>
/// 写不写得出由 <see cref="FlakyTextConverter.Broken"/> 决定的测试响应
/// </summary>
/// <param name="Text">回显的名字</param>
internal sealed record FlakyReply([property: JsonConverter(typeof(FlakyTextConverter))] string Text);
