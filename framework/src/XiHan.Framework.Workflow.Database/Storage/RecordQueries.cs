// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Database.Storage;

/// <summary>
/// 存储共用的仓储读写
/// </summary>
/// <remarks>
/// 按标识批量查找与查询都以 <see cref="EntityQuery.DefaultMaxTake"/> 为一批，超过的分批或分页循环；批量写入把逐项结果汇总成一个结果
/// </remarks>
internal static class RecordQueries
{
    /// <summary>
    /// 按标识批量查找：去重后每 <see cref="EntityQuery.DefaultMaxTake"/> 个一批，不存在的不在结果里
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="repository">仓储</param>
    /// <param name="ids">标识，可以有重复</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>找到的行</returns>
    public static async Task<List<TEntity>> FindManyAsync<TEntity>(IRepository<TEntity, string> repository, IEnumerable<string> ids, CancellationToken cancellationToken)
        where TEntity : class, IEntity<string>
    {
        var distinct = ids.Distinct(StringComparer.Ordinal).ToList();
        var found = new List<TEntity>(distinct.Count);
        // 按一批的上限分段查
        for (var offset = 0; offset < distinct.Count; offset += EntityQuery.DefaultMaxTake)
        {
            var batch = distinct.GetRange(offset, Math.Min(EntityQuery.DefaultMaxTake, distinct.Count - offset));
            found.AddRange(await repository.FindManyAsync(batch, cancellationToken).ConfigureAwait(false));
        }

        return found;
    }

    /// <summary>
    /// 把标识集合切成每 <see cref="EntityQuery.DefaultMaxTake"/> 个一批，供 <c>IN</c> 条件使用
    /// </summary>
    /// <param name="ids">标识，可以有重复</param>
    /// <returns>一批批的标识；没有标识时一批也没有</returns>
    public static IEnumerable<List<string>> Batches(IEnumerable<string> ids)
    {
        var distinct = ids.Distinct(StringComparer.Ordinal).ToList();
        for (var offset = 0; offset < distinct.Count; offset += EntityQuery.DefaultMaxTake)
        {
            yield return distinct.GetRange(offset, Math.Min(EntityQuery.DefaultMaxTake, distinct.Count - offset));
        }
    }

    /// <summary>
    /// 按查询的过滤与排序分页读完
    /// </summary>
    /// <remarks>
    /// 每页 <see cref="EntityQuery.DefaultMaxTake"/> 条，直到不足一页或达到 <paramref name="limit"/>。查询的排序必须是全序，分页才不重不漏
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="repository">仓储</param>
    /// <param name="query">带过滤与排序的查询，分页由本方法加</param>
    /// <param name="limit">最多读几条；为 <see langword="null"/> 时读完</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>符合条件的行，次序与查询一致</returns>
    public static async Task<List<TEntity>> ListAllAsync<TEntity>(IRepository<TEntity, string> repository, EntityQuery<TEntity> query, int? limit, CancellationToken cancellationToken)
        where TEntity : class, IEntity<string>
    {
        var rows = new List<TEntity>();
        var skip = 0;
        // 一页一页往下读
        while (true)
        {
            var take = limit is { } max ? Math.Min(EntityQuery.DefaultMaxTake, max - rows.Count) : EntityQuery.DefaultMaxTake;
            // 已经读到上限
            if (take <= 0)
            {
                return rows;
            }

            var page = await repository.ListAsync(query.Page(skip, take), cancellationToken).ConfigureAwait(false);
            rows.AddRange(page);
            // 不足一页：后面没有了
            if (page.Count < take)
            {
                return rows;
            }

            skip += page.Count;
        }
    }

    /// <summary>
    /// 新增或整体替换
    /// </summary>
    /// <remarks>
    /// 已有的行整行更新，没有的新增；同一批里同一标识后者覆盖前者。任一项失败即整体失败（由调用方据此回滚）
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="repository">仓储</param>
    /// <param name="rows">要写入的行</param>
    /// <param name="copy">把新内容（第一个参数）复制到已取回的行（第二个参数）</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>全部写入为成功，否则为第一个失败</returns>
    public static async ValueTask<Result> UpsertAsync<TEntity>(IRepository<TEntity, string> repository, IReadOnlyList<TEntity> rows, Action<TEntity, TEntity> copy, CancellationToken cancellationToken)
        where TEntity : class, IEntity<string>
    {
        // 没有要写的
        if (rows.Count == 0)
        {
            return Result.Success();
        }

        // 后出现的项覆盖同一标识先出现的项，一行只写一次
        var latest = new Dictionary<string, TEntity>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            latest[row.Id] = row;
        }

        // 先取回已有的行：取到的更新，剩下的新增
        var existing = await FindManyAsync(repository, latest.Keys, cancellationToken).ConfigureAwait(false);
        var updates = new List<TEntity>(existing.Count);
        foreach (var current in existing)
        {
            // 把新内容复制到取回的行上再更新：并发戳等由协议维护的列保持在取回的实例里
            copy(latest[current.Id], current);
            updates.Add(current);
            latest.Remove(current.Id);
        }

        var additions = latest.Values.ToList();
        var updated = updates.Count == 0 ? [] : await repository.UpdateRangeAsync(updates, cancellationToken).ConfigureAwait(false);
        var added = additions.Count == 0 ? [] : await repository.AddRangeAsync(additions, cancellationToken).ConfigureAwait(false);
        // 两组结果里有任一项失败就报告第一个
        return FirstFailure(updated) ?? FirstFailure(added) ?? Result.Success();
    }

    /// <summary>
    /// 批量更新这些行
    /// </summary>
    /// <remarks>
    /// 任一项失败即整体失败（由调用方据此回滚）
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="repository">仓储</param>
    /// <param name="rows">要更新的行，已取回且改好</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>全部更新为成功，否则为第一个失败</returns>
    public static async ValueTask<Result> UpdateManyAsync<TEntity>(IRepository<TEntity, string> repository, IReadOnlyList<TEntity> rows, CancellationToken cancellationToken)
        where TEntity : class, IEntity<string>
    {
        // 没有要更新的
        if (rows.Count == 0)
        {
            return Result.Success();
        }

        var updated = await repository.UpdateRangeAsync(rows, cancellationToken).ConfigureAwait(false);
        return FirstFailure(updated) ?? Result.Success();
    }

    /// <summary>
    /// 批量删除这些行
    /// </summary>
    /// <remarks>
    /// 任一项失败即整体失败
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="repository">仓储</param>
    /// <param name="rows">要删除的行</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>全部删除为成功，否则为第一个失败</returns>
    public static async ValueTask<Result> RemoveManyAsync<TEntity>(IRepository<TEntity, string> repository, IReadOnlyList<TEntity> rows, CancellationToken cancellationToken)
        where TEntity : class, IEntity<string>
    {
        // 没有要删的
        if (rows.Count == 0)
        {
            return Result.Success();
        }

        var removed = await repository.RemoveRangeAsync(rows, cancellationToken).ConfigureAwait(false);
        return FirstFailure(removed) ?? Result.Success();
    }

    /// <summary>
    /// 逐项结果里的第一个失败
    /// </summary>
    /// <remarks>
    /// 没有为 <see langword="null"/>
    /// </remarks>
    /// <param name="results">逐项结果</param>
    /// <returns>第一个失败；全部成功为 <see langword="null"/></returns>
    private static Result? FirstFailure(IReadOnlyList<Result> results)
    {
        foreach (var result in results)
        {
            // 遇到失败就停，后面的不再看
            if (result.IsFailure)
            {
                return result;
            }
        }

        return null;
    }
}
