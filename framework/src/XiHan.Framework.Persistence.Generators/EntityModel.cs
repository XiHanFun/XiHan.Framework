// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.CodeAnalysis;

namespace XiHan.Framework.Persistence.Generators;

/// <summary>
/// 一个待生成的实体：类型、键类型、实现的协议与是否生成过滤规约
/// </summary>
internal sealed class EntityModel
{
    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="type">实体类</param>
    /// <param name="keyType">标识类型</param>
    /// <param name="isSoftDeletable">是否支持软删除</param>
    /// <param name="isMultiTenant">是否多租户</param>
    /// <param name="generateFilters">是否生成过滤规约类；已有同名类型时为假</param>
    public EntityModel(INamedTypeSymbol type, ITypeSymbol keyType, bool isSoftDeletable, bool isMultiTenant, bool generateFilters)
    {
        Type = type;
        KeyType = keyType;
        IsSoftDeletable = isSoftDeletable;
        IsMultiTenant = isMultiTenant;
        GenerateFilters = generateFilters;
    }

    /// <summary>
    /// 实体类型
    /// </summary>
    public INamedTypeSymbol Type { get; }

    /// <summary>
    /// 键类型
    /// </summary>
    public ITypeSymbol KeyType { get; }

    /// <summary>
    /// 是否实现 <c>ISoftDeletable</c>
    /// </summary>
    public bool IsSoftDeletable { get; }

    /// <summary>
    /// 是否实现 <c>IMultiTenant</c>
    /// </summary>
    public bool IsMultiTenant { get; }

    /// <summary>
    /// 是否生成 <c>&lt;实体&gt;Filters</c>（实现了软删除或租户协议且没有同名冲突）
    /// </summary>
    public bool GenerateFilters { get; }

    /// <summary>
    /// 过滤规约类名
    /// </summary>
    public string FiltersName => Type.Name + "Filters";
}
