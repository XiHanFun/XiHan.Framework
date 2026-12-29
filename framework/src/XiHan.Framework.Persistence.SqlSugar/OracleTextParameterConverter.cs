// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 把文本写成 Oracle 的参数
/// </summary>
/// <remarks>
/// 参数名直接带 Oracle 的前缀：语句里出现 <c>@</c> 时 SqlSugar 对每个参数把整条语句替换一遍
/// </remarks>
internal class OracleTextParameterConverter : TextParameterConverter
{
    /// <inheritdoc />
    protected override SugarParameter Create(string name, string text) => new($":{name}", text, System.Data.DbType.String);
}
