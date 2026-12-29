// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using NpgsqlTypes;
using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 把文本写成由 PostgreSQL 按列推断类型的参数
/// </summary>
/// <remarks>
/// 字符串属性可以对应 <c>jsonb</c>、<c>uuid</c>、<c>inet</c> 等列。这些列收字面量，不收 <c>text</c> 类型的参数；不标类型的参数与字面量的规则相同
/// </remarks>
internal sealed class PostgreSqlTextParameterConverter : TextParameterConverter
{
    /// <inheritdoc />
    protected override SugarParameter Create(string name, string text) => new($"@{name}", text) { CustomDbType = NpgsqlDbType.Unknown };
}
