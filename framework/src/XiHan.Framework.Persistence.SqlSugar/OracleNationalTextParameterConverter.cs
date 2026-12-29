// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 把文本写成 Oracle 国家字符集的参数
/// </summary>
/// <remarks>
/// 库的字符集不是 Unicode 时，<c>nvarchar2</c> 列里的汉字只有这样传才不丢
/// </remarks>
internal sealed class OracleNationalTextParameterConverter : OracleTextParameterConverter
{
    /// <inheritdoc />
    protected override SugarParameter Create(string name, string text)
    {
        var parameter = base.Create(name, text);
        parameter.IsNvarchar2 = true;
        return parameter;
    }
}
