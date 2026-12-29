// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Serialization;

namespace XiHan.Framework.Kernel.Tests.Fixtures;

/// <summary>
/// 由转换器把同一个成员写两次的对象
/// </summary>
/// <param name="Name">写两次的成员名</param>
[JsonConverter(typeof(RepeatedMemberConverter))]
internal sealed record RepeatedMember(string Name);
