// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Data;
using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 把文本写成语句的参数
/// </summary>
/// <remarks>
/// 只由 <see cref="TextParameters"/> 换到一次写入的列上，不登记到实体的映射，不参与读取
/// </remarks>
internal class TextParameterConverter : ISugarDataConverter
{
    /// <inheritdoc />
    public SugarParameter ParameterConverter<T>(object value, int columnIndex) => Create($"xh_text_{columnIndex}", (string)value);

    /// <inheritdoc />
    public T QueryConverter<T>(IDataRecord dataRecord, int dataRecordIndex) => throw new NotSupportedException("This converter only writes text parameters.");

    /// <summary>
    /// 建出参数
    /// </summary>
    /// <param name="name">参数名，不带前缀，同一语句内不重复</param>
    /// <param name="text">文本</param>
    /// <returns>交给 SqlSugar 的参数</returns>
    protected virtual SugarParameter Create(string name, string text) => new($"@{name}", text, System.Data.DbType.String);
}
