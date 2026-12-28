// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 把主键里的 <see cref="DateTime"/> 写成 <c>datetime2</c> 参数
/// </summary>
/// <remarks>
/// SqlClient 把 <see cref="System.Data.DbType.DateTime"/> 的参数当 <c>datetime</c> 传，只剩 1/300 秒
/// </remarks>
internal sealed class SqlServerTimeParameterConverter : TimeParameterConverter
{
    /// <inheritdoc />
    protected override System.Data.DbType ParameterType => System.Data.DbType.DateTime2;
}
