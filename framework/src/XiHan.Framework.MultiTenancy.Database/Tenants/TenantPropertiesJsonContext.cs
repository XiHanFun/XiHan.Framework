// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Serialization;

namespace XiHan.Framework.MultiTenancy.Database.Tenants;

/// <summary>
/// 租户属性列（<see cref="TenantRecord.PropertiesJson"/>）的源生成序列化上下文
/// </summary>
/// <remarks>
/// 键区分大小写的字符串字典，不用反射，保持 AOT 兼容
/// </remarks>
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class TenantPropertiesJsonContext : JsonSerializerContext;
