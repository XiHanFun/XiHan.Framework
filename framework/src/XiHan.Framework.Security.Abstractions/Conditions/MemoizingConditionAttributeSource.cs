// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Security.Abstractions.Conditions;

/// <summary>
/// 带记忆的属性来源
/// </summary>
/// <remarks>
/// 同一属性只向内层取一次。按单次调用使用，不是线程安全的；<see cref="ConditionAttributeValueState.Deferred"/> 不记忆，补齐后再取能拿到值
/// </remarks>
/// <param name="inner">内层来源</param>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class MemoizingConditionAttributeSource(IConditionAttributeSource inner) : IConditionAttributeSource
{
    /// <summary>
    /// 内层来源
    /// </summary>
    private readonly IConditionAttributeSource _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    /// <summary>
    /// 已取到的值，按规范名（不区分大小写）
    /// </summary>
    private readonly Dictionary<string, ConditionAttributeValue> _values = new(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    public async ValueTask<ConditionAttributeValue> GetAsync(string canonicalName, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(canonicalName);
        // 取过的直接用，同一个属性只问一次内层来源
        if (_values.TryGetValue(canonicalName, out var cached))
        {
            return cached;
        }

        var value = await _inner.GetAsync(canonicalName, cancellationToken).ConfigureAwait(false);
        // 暂不可得的不记：之后可能就取得到了；取不到的会记住
        if (value.State != ConditionAttributeValueState.Deferred)
        {
            _values[canonicalName] = value;
        }

        return value;
    }
}
