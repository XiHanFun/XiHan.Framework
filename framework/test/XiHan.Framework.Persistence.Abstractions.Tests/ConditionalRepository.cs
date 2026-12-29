// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Tests;

/// <summary>
/// 带按条件写入的仓储：记下收到的列与选项，按条件写入一律返回 3 行
/// </summary>
internal sealed class ConditionalRepository : PlainRepository<Widget>, IConditionalRepository<Widget>
{
    /// <summary>
    /// 收到的更新里的属性名，按先后
    /// </summary>
    public List<string> Updated { get; } = [];

    /// <summary>
    /// 最近一次更新的选项
    /// </summary>
    public UpdateWhereOptions? Options { get; private set; }

    /// <inheritdoc />
    public ValueTask<Result<long>> UpdateWhereAsync(EntityQuery<Widget> query, EntityUpdate<Widget> update, UpdateWhereOptions options, CancellationToken cancellationToken)
    {
        Queries.Add(query);
        Updated.AddRange(update.Properties);
        Options = options;
        return ValueTask.FromResult<Result<long>>(3L);
    }

    /// <inheritdoc />
    public ValueTask<Result<long>> PurgeWhereAsync(EntityQuery<Widget> query, CancellationToken cancellationToken)
    {
        Queries.Add(query);
        return ValueTask.FromResult<Result<long>>(3L);
    }
}
