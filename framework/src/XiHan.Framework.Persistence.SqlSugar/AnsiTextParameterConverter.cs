// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 把文本写成非 Unicode 的参数
/// </summary>
/// <remarks>
/// SQL Server 的 <c>varchar</c> 列与 Unicode 参数比较时逐行转换，用不上索引
/// </remarks>
internal sealed class AnsiTextParameterConverter : TextParameterConverter
{
    /// <inheritdoc />
    protected override SugarParameter Create(string name, string text) => new($"@{name}", text, System.Data.DbType.AnsiString);
}
