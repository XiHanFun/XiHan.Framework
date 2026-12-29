// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Persistence.Abstractions.Filters;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Conformance.Fixtures;

/// <summary>
/// 按金额过滤订单的套件过滤器
/// </summary>
/// <param name="settings">用例设置的开关</param>
internal sealed class ConformanceAmountFilter(ConformanceFilterSettings settings) : IEntityFilter<ConformanceOrder>
{
    /// <summary>
    /// 过滤器名
    /// </summary>
    public const string FilterName = "conformance.amount";

    /// <summary>
    /// 失败时返回的错误码
    /// </summary>
    public const string FailureCode = "CONFORMANCE_UNAVAILABLE_001";

    /// <inheritdoc />
    public string Name => FilterName;

    /// <inheritdoc />
    public ValueTask<Result<EntityFilterCriteria<ConformanceOrder>>> ResolveAsync(EntityFilterContext context, CancellationToken cancellationToken)
    {
        // 先取到局部变量再捕获：条件里是参数而不是对单例的引用，翻译与内存判定都按这次的值
        var max = settings.MaxAmount;
        return ValueTask.FromResult<Result<EntityFilterCriteria<ConformanceOrder>>>(settings.Amount switch
        {
            ConformanceFilterMode.MaxAmount => EntityFilterCriteria.Where<ConformanceOrder>(o => o.Amount <= max),
            ConformanceFilterMode.Nothing => EntityFilterCriteria.Nothing<ConformanceOrder>(),
            ConformanceFilterMode.Fail => Error.Literal(FailureCode, "The conformance filter cannot resolve its criteria."),
            _ => EntityFilterCriteria.Unrestricted<ConformanceOrder>(),
        });
    }
}
