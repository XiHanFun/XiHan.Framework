// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Linq.Expressions;
using XiHan.Framework.Domain.Specifications;
using XiHan.Framework.Kernel.Validation;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Queries;

/// <summary>
/// 实体查询
/// </summary>
/// <remarks>
/// 过滤、排序、分页。不可变，用 <c>with</c> 或链式方法派生
/// </remarks>
/// <typeparam name="T">实体类型</typeparam>
[ApiLevel(Stability.Stable, "5.0")]
public sealed record EntityQuery<T>
{
    /// <summary>
    /// 本版查询条件的修订号
    /// </summary>
    /// <remarks>
    /// Provider 在入口以 <c>Validate(EntityQuery&lt;T&gt;.Revision)</c> 传入，常量在编译时写进 Provider，遇到更新的条件即失败；以后新增条件时加 1，新条件记在新修订号下（RFC-0001「Provider 契约的演进」，ADR-0228）。修订 1：<see cref="Unbounded"/> 以外的全部条件；修订 2：<see cref="Unbounded"/>
    /// </remarks>
    public const int Revision = 2;

    /// <summary>
    /// 这次查询用到的条件里最高的修订号
    /// </summary>
    /// <remarks>
    /// 没有用到新条件时不变，旧 Provider 照常服务。以后新增条件时按设置了的条件取其中最高的修订号，不要直接返回 <see cref="Revision"/>
    /// </remarks>
    /// <returns>修订号，Provider 认识的低于它就拒绝这次查询</returns>
    private int RequiredRevision() => Unbounded ? 2 : 1;

    /// <summary>
    /// 核对这次用到的条件 Provider 是否都认识
    /// </summary>
    /// <param name="supportedRevision">Provider 编译时取到的 <see cref="Revision"/></param>
    /// <returns>成功；用到了更新的条件时为 <c>KERNEL_VALIDATION_007</c></returns>
    public Result Validate(int supportedRevision) => QueryRevision.Check(nameof(EntityQuery<T>), RequiredRevision(), supportedRevision);

    /// <summary>
    /// 过滤规约
    /// </summary>
    /// <remarks>
    /// <see langword="null"/> 为不过滤
    /// </remarks>
    public ISpecification<T>? Filter { get; init; }

    /// <summary>
    /// 排序，按顺序应用
    /// </summary>
    public IReadOnlyList<Ordering<T>> Orderings { get; init; } = [];

    /// <summary>
    /// 跳过条数
    /// </summary>
    public int Skip
    {
        get => field;
        // 负数构不成查询；不限条数的查询没有「跳过几行」可言
        init => field = value switch
        {
            < 0 => throw new ArgumentOutOfRangeException(nameof(value), value, "'Skip' must not be negative."),
            > 0 when Unbounded => throw new ArgumentException("'Skip' cannot be combined with 'Unbounded'.", nameof(value)),
            _ => value,
        };
    }

    /// <summary>
    /// 取出条数上限
    /// </summary>
    /// <remarks>
    /// 1 到 <see cref="EntityQuery.DefaultMaxTake"/>，缺省取上限。大于上限是调用方可以改正的输入（上限是存储一侧的约束，调用方事先不知道）：抛出携带 <see cref="PersistenceErrors.TakeExceeded"/> 的 <see cref="FrameworkException"/>，调用里由 Transaction 阶段回滚并转为同码的校验结果（HTTP 400），之外仍是异常。小于 1 构不成查询，是编程错误，抛出 <see cref="ArgumentOutOfRangeException"/>。不静默截断：要更多行就分页。Provider 不得返回超过此数的结果
    /// </remarks>
    public int Take
    {
        get => field;
        // 小于 1 是编程错误，超过上限是调用方能改正的输入，两者抛出不同的异常
        init => field = value switch
        {
            < 1 => throw new ArgumentOutOfRangeException(nameof(value), value, "'Take' must be at least 1."),
            > EntityQuery.DefaultMaxTake => throw new TakeExceededException(value),
            < EntityQuery.DefaultMaxTake when Unbounded => throw new ArgumentException("'Take' cannot be combined with 'Unbounded'.", nameof(value)),
            _ => value,
        };
    } = EntityQuery.DefaultMaxTake;

    /// <summary>
    /// 是否不限条数，取出全部匹配的行
    /// </summary>
    /// <remarks>
    /// 由 <see cref="Repositories.RepositoryExtensions"/> 的 <c>ListAllAsync</c> 设置，平时不用自己写。不能与 <see cref="Skip"/>、<see cref="Take"/> 同时用，先后设置都抛出 <see cref="ArgumentException"/>。属于修订 2：不认识它的 Provider 以 <c>KERNEL_VALIDATION_007</c> 拒绝，不会悄悄只给前 <see cref="EntityQuery.DefaultMaxTake"/> 行
    /// </remarks>
    [ApiLevel(Stability.Preview, "5.0")]
    public bool Unbounded
    {
        get => field;
        init => field = !value || (Skip == 0 && Take == EntityQuery.DefaultMaxTake)
            ? value
            : throw new ArgumentException("'Unbounded' cannot be combined with 'Skip' or 'Take'.", nameof(value));
    }

    /// <summary>
    /// 是否包含已软删除的实体
    /// </summary>
    public bool IncludeDeleted { get; init; }

    /// <summary>
    /// 时间范围提示
    /// </summary>
    /// <remarks>
    /// 按时间分表 / 分区的 Provider 据此只扫描范围内的表（SqlSugar 分表按 <c>[SplitField]</c> 列的 UTC 时刻选表）。它不是过滤条件：不分表的实体与不支持范围的 Provider 忽略它，范围之外的行照常返回；要按时间过滤另写规约。<see langword="null"/> 为不限定
    /// </remarks>
    public TimeRange? TimeRange { get; init; }

    /// <summary>
    /// 派生带过滤的查询
    /// </summary>
    /// <param name="filter">要追加的过滤条件</param>
    /// <returns>派生出的新查询；原查询不变</returns>
    public EntityQuery<T> Where(ISpecification<T> filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        // 已有过滤时与新条件取 And；先把已有的 ISpecification 包成 Specification 才能使用组合方法
        return this with { Filter = Filter is null ? filter : new Specification<T>(Filter.Criteria).And(filter) };
    }

    /// <summary>
    /// 派生带过滤的查询，条件直接写成 lambda
    /// </summary>
    /// <param name="criteria">要追加的过滤条件</param>
    /// <returns>派生出的新查询；原查询不变</returns>
    [ApiLevel(Stability.Preview, "5.0")]
    public EntityQuery<T> Where(Expression<Func<T, bool>> criteria) => Where(new Specification<T>(criteria));

    /// <summary>
    /// 派生追加排序的查询
    /// </summary>
    /// <remarks>
    /// <c>descending</c> 取 <c>false</c>
    /// </remarks>
    /// <param name="keySelector">排序的键；已有排序时排在它们之后</param>
    /// <returns>派生出的新查询；原查询不变</returns>
    public EntityQuery<T> OrderBy(Expression<Func<T, object?>> keySelector)
        => OrderBy(keySelector, false);

    /// <summary>
    /// 派生追加排序的查询
    /// </summary>
    /// <param name="keySelector">排序的键；已有排序时排在它们之后</param>
    /// <param name="descending">为真时降序，为假时升序</param>
    /// <returns>派生出的新查询；原查询不变</returns>
    public EntityQuery<T> OrderBy(Expression<Func<T, object?>> keySelector, bool descending)
    {
        ArgumentNullException.ThrowIfNull(keySelector);
        return this with { Orderings = [.. Orderings, new Ordering<T>(keySelector, descending)] };
    }

    /// <summary>
    /// 派生分页的查询
    /// </summary>
    /// <remarks>
    /// <paramref name="skip"/> 为负、<paramref name="take"/> 小于 1 抛出 <see cref="ArgumentOutOfRangeException"/>；<paramref name="take"/> 大于 <see cref="EntityQuery.DefaultMaxTake"/> 抛出携带 <see cref="PersistenceErrors.TakeExceeded"/> 的 <see cref="FrameworkException"/>（调用里转为校验结果）
    /// </remarks>
    /// <param name="skip">跳过的行数，不小于 0</param>
    /// <param name="take">取出的行数，从 1 到 <c>EntityQuery.DefaultMaxTake</c></param>
    /// <returns>派生出的新查询；原查询不变</returns>
    public EntityQuery<T> Page(int skip, int take) => this with { Skip = skip, Take = take };

    /// <summary>
    /// 派生带时间范围提示的查询（两端都含）
    /// </summary>
    /// <remarks>
    /// 只影响分表 / 分区实体扫描的表，不过滤行
    /// </remarks>
    /// <param name="from">起始时刻（含）</param>
    /// <param name="to">结束时刻（含），不早于 <paramref name="from"/></param>
    /// <returns>派生出的新查询；原查询不变</returns>
    public EntityQuery<T> Within(DateTimeOffset from, DateTimeOffset to) => this with { TimeRange = new TimeRange(from, to) };
}
