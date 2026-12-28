// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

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
