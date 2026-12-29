// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Primitives;

/// <summary>
/// <see cref="PipelineStage"/> 与清单中小写阶段名的互转
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public static class PipelineStageExtensions
{
    /// <summary>
    /// 清单中的小写阶段名，下标即 <see cref="PipelineStage"/> 的枚举值
    /// </summary>
    private static readonly string[] _names =
    [
        "ingress", "observe", "resilience", "authenticate", "tenant", "authorize", "validate", "idempotency", "transaction", "handle", "egress",
    ];

    /// <summary>
    /// 全部阶段，按执行顺序
    /// </summary>
    public static IReadOnlyList<PipelineStage> All { get; } =
        [PipelineStage.Ingress, PipelineStage.Observe, PipelineStage.Resilience, PipelineStage.Authenticate, PipelineStage.Tenant, PipelineStage.Authorize, PipelineStage.Validate, PipelineStage.Idempotency, PipelineStage.Transaction, PipelineStage.Handle, PipelineStage.Egress];

    /// <summary>
    /// 清单中的小写阶段名
    /// </summary>
    /// <param name="stage">管道阶段</param>
    /// <returns>小写阶段名；不是已定义的阶段时抛出</returns>
    public static string ToManifestName(this PipelineStage stage)
    {
        var index = (int)stage;
        return index >= 0 && index < _names.Length
            ? _names[index]
            : throw new ArgumentOutOfRangeException(nameof(stage), stage, "Unknown pipeline stage.");
    }

    /// <summary>
    /// 从清单中的小写阶段名解析
    /// </summary>
    /// <param name="name">清单里的阶段名；可以为 <see langword="null"/></param>
    /// <param name="stage">解析出的阶段；不认识时为缺省值，不可使用</param>
    /// <returns>认得该名字时为真</returns>
    public static bool TryParse(string? name, out PipelineStage stage)
    {
        var index = name is null ? -1 : Array.IndexOf(_names, name);
        stage = index >= 0 ? (PipelineStage)index : default;
        return index >= 0;
    }
}
