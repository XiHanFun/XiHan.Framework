// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.Data;
using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 把主键里的 <see cref="DateTime"/> 写成语句的参数
/// </summary>
/// <remarks>
/// 只由 <see cref="TextParameters"/> 换到一次写入的列上，不登记到实体的映射，不参与读取
/// </remarks>
internal class TimeParameterConverter : ISugarDataConverter
{
    /// <summary>
    /// 参数的类型
    /// </summary>
    protected virtual System.Data.DbType ParameterType => System.Data.DbType.DateTime;

    /// <inheritdoc />
    public SugarParameter ParameterConverter<T>(object value, int columnIndex) => new($"@xh_time_{columnIndex}", value, ParameterType);

    /// <inheritdoc />
    public T QueryConverter<T>(IDataRecord dataRecord, int dataRecordIndex) => throw new NotSupportedException("This converter only writes time parameters.");
}
