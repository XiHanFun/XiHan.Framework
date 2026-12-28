// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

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
