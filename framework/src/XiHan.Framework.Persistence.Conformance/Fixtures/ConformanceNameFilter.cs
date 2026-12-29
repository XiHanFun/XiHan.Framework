// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Persistence.Abstractions.Filters;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Conformance.Fixtures;

/// <summary>
/// 隐藏名为 <c>hidden</c> 的订单的套件过滤器
/// </summary>
/// <param name="settings">用例设置的开关</param>
internal sealed class ConformanceNameFilter(ConformanceFilterSettings settings) : IEntityFilter<ConformanceOrder>
{
    /// <summary>
    /// 过滤器名
    /// </summary>
    public const string FilterName = "conformance.name";

    /// <inheritdoc />
    public string Name => FilterName;

    /// <inheritdoc />
    public ValueTask<Result<EntityFilterCriteria<ConformanceOrder>>> ResolveAsync(EntityFilterContext context, CancellationToken cancellationToken)
        => ValueTask.FromResult<Result<EntityFilterCriteria<ConformanceOrder>>>(settings.HideNamedHidden
            ? EntityFilterCriteria.Where<ConformanceOrder>(static o => o.Name != "hidden")
            : EntityFilterCriteria.Unrestricted<ConformanceOrder>());
}
