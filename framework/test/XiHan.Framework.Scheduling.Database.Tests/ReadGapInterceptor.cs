// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace XiHan.Framework.Scheduling.Database.Tests;

/// <summary>
/// 把 EF Core 的读完成事件接到读后间隙
/// </summary>
/// <param name="gap">读后间隙</param>
internal sealed class ReadGapInterceptor(ReadGap gap) : DbCommandInterceptor
{
    /// <inheritdoc />
    public override ValueTask<InterceptionResult> DataReaderClosingAsync(DbCommand command, DataReaderClosingEventData eventData, InterceptionResult result)
    {
        ArgumentNullException.ThrowIfNull(command);
        // 读取器关闭时这条查询的行已经全部取回
        gap.OnExecuted(command.CommandText);
        return ValueTask.FromResult(result);
    }
}
