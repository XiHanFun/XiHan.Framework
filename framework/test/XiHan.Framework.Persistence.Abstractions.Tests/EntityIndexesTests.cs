// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Domain.Entities;

namespace XiHan.Framework.Persistence.Abstractions.Tests;

/// <summary>
/// <see cref="EntityIndexes.Resolve"/>：命名规则、显式的名字、软删除实体的唯一索引、声明错误
/// </summary>
public sealed class EntityIndexesTests
{
    [Fact]
    public void Resolve_NamesIndexesFromTableAndColumnAbbreviations_SortedByName()
    {
        var indexes = EntityIndexes.Resolve(typeof(Order), "Order");

        Assert.Equal(
            [
                ("IX_Order_ETa_Leco", new[] { nameof(Order.ETag), nameof(Order.Legacy_code) }, false),
                ("IX_Order_HTSeNa", new[] { nameof(Order.HTTPServerName) }, false),
                ("UX_Order_TeId_NeFiAt", new[] { nameof(Order.TenantId), nameof(Order.NextFireAt) }, true),
            ],
            indexes.Select(static i => (i.Name, i.Properties.ToArray(), i.IsUnique)));
    }

    [Fact]
    public void Resolve_UsesTheDeclaredName_InsteadOfDerivingIt()
    {
        var indexes = EntityIndexes.Resolve(typeof(Named), "named_record").ToDictionary(static i => i.Name);

        // 显式的名字原样使用，不带表名与缩写；没给名字的照规则推出
        Assert.Equal(["IX_named_record_Sl", "ux_named_record_tenant_id_slug"], indexes.Keys.Order(StringComparer.Ordinal));
        Assert.Equal([nameof(Named.TenantId), nameof(Named.Slug)], indexes["ux_named_record_tenant_id_slug"].Properties);
        // 软删除实体的唯一索引照样只约束未删除的行
        Assert.True(indexes["ux_named_record_tenant_id_slug"].ExcludesDeleted);
    }

    [Fact]
    public void Resolve_ReplacesCharactersOutsideIdentifiersInTheTableName()
    {
        var index = EntityIndexes.Resolve(typeof(Order), "dbo.order-items").Single(static i => i.IsUnique);

        Assert.Equal("UX_dbo_order_items_TeId_NeFiAt", index.Name);
    }

    [Fact]
    public void Resolve_MakesUniqueIndexesOfSoftDeletableEntities_PartialOverUndeletedRows()
    {
        var indexes = EntityIndexes.Resolve(typeof(Article), "Article").ToDictionary(static i => i.Name);

        // 唯一索引只约束未删除的行：列就是声明的列，删除标记在条件里
        Assert.Equal([nameof(Article.TenantId), nameof(Article.Slug)], indexes["UX_Article_TeId_Sl"].Properties);
        Assert.True(indexes["UX_Article_TeId_Sl"].ExcludesDeleted);
        // 普通索引不加条件
        Assert.Equal([nameof(Article.Slug)], indexes["IX_Article_Sl"].Properties);
        Assert.False(indexes["IX_Article_Sl"].ExcludesDeleted);
        // 声明里显式写了删除标记的，是应用选择的普通唯一索引
        Assert.Equal([nameof(Article.Code), nameof(ISoftDeletable.IsDeleted)], indexes["UX_Article_Co_IsDe"].Properties);
        Assert.False(indexes["UX_Article_Co_IsDe"].ExcludesDeleted);
    }

    [Fact]
    public void Resolve_KeepsUniqueIndexesOfEntitiesWithoutSoftDelete_Unconditional()
    {
        var index = EntityIndexes.Resolve(typeof(Order), "Order").Single(static i => i.IsUnique);

        Assert.False(index.ExcludesDeleted);
    }

    [Fact]
    public void Resolve_ReturnsEmpty_WhenNothingIsDeclared()
    {
        Assert.Empty(EntityIndexes.Resolve(typeof(Widget), "Widget"));
    }

    [Theory]
    [InlineData(typeof(EmptyDeclaration), "without properties")]
    [InlineData(typeof(BlankProperty), "blank property name")]
    [InlineData(typeof(RepeatedProperty), "repeats property 'Code'")]
    [InlineData(typeof(UnknownProperty), "on 'Missing', which is not a public instance property")]
    [InlineData(typeof(CollidingNames), "more than one index named 'IX_CollidingNames_TeId'")]
    [InlineData(typeof(SameColumns), "more than one index on ('Code')")]
    // 显式的名字原样拼进语句：只收各数据库上都不必加引号的标识符
    [InlineData(typeof(EmptyName), "declares an index named ''; an explicit name starts with a letter")]
    [InlineData(typeof(DigitFirstName), "declares an index named '1ux_code'; an explicit name starts with a letter")]
    [InlineData(typeof(QuotedName), "declares an index named 'ux\"code'; an explicit name starts with a letter")]
    [InlineData(typeof(LongName), "is longer than 63 characters; shorten the name")]
    // 显式的名字与推出的名字只差大小写也是同名：PostgreSQL 折成小写、Oracle 存成大写（报出的是后读到的那个，特性的读出顺序不保证）
    [InlineData(typeof(ExplicitCollision), "more than one index named")]
    // 多租户实体的唯一索引不含 TenantId：修之前照建，撞键告诉调用方别的租户已有这个键（ADR-0198）
    [InlineData(typeof(TenantlessUnique), "unique index 'UX_TenantlessUnique_Co' of multi-tenant entity")]
    [InlineData(typeof(AcrossTenantsWithTenant), "declares AcrossTenants on index 'UX_AcrossTenantsWithTenant_TeId_Co'")]
    [InlineData(typeof(AcrossTenantsOnPlatformEntity), "declares AcrossTenants on index 'UX_AcrossTenantsOnPlatformEntity_Co'")]
    public void Resolve_RejectsInvalidDeclarations(Type entityType, string reason)
    {
        var error = Assert.Throws<InvalidOperationException>(() => EntityIndexes.Resolve(entityType, entityType.Name));

        Assert.Contains(reason, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_RejectsNamesLongerThanTheLimit_WithoutTruncating()
    {
        // 最长的是 UX_<表名>_TeId_NeFiAt：表名再长一个字符就超过上限
        var fits = new string('t', EntityIndexes.MaxNameLength - "UX__TeId_NeFiAt".Length);

        Assert.Equal(EntityIndexes.MaxNameLength, EntityIndexes.Resolve(typeof(Order), fits).Max(static i => i.Name.Length));
        var error = Assert.Throws<InvalidOperationException>(() => EntityIndexes.Resolve(typeof(Order), fits + "t"));
        Assert.Contains($"longer than {EntityIndexes.MaxNameLength} characters", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_RejectsBlankTable()
    {
        Assert.Throws<ArgumentException>(() => EntityIndexes.Resolve(typeof(Order), " "));
    }

    /// <summary>
    /// 普通实体：唯一索引、首字母缩写词、下划线分词
    /// </summary>
    [EntityIndex(nameof(TenantId), nameof(NextFireAt), IsUnique = true)]
    [EntityIndex(nameof(HTTPServerName))]
    [EntityIndex(nameof(ETag), nameof(Legacy_code))]
    private sealed class Order : IEntity<Guid>
    {
        /// <inheritdoc />
        public Guid Id { get; init; }

        /// <summary>
        /// 租户
        /// </summary>
        public string TenantId { get; set; } = string.Empty;

        /// <summary>
        /// 下一次时刻
        /// </summary>
        public DateTimeOffset? NextFireAt { get; set; }

        /// <summary>
        /// 连续大写开头的名字：<c>HTTP</c> 与 <c>Server</c> 分成两个词
        /// </summary>
        public string HTTPServerName { get; set; } = string.Empty;

        /// <summary>
        /// 单字母词：<c>E</c> 与 <c>Tag</c>
        /// </summary>
        public string ETag { get; set; } = string.Empty;

        /// <summary>
        /// 下划线分词
        /// </summary>
        public string Legacy_code { get; set; } = string.Empty;
    }

    /// <summary>
    /// 软删除实体
    /// </summary>
    [EntityIndex(nameof(TenantId), nameof(Slug), IsUnique = true)]
    [EntityIndex(nameof(Slug))]
    [EntityIndex(nameof(Code), nameof(IsDeleted), IsUnique = true)]
    private sealed class Article : IEntity<Guid>, ISoftDeletable
    {
        /// <inheritdoc />
        public Guid Id { get; init; }

        /// <summary>
        /// 租户
        /// </summary>
        public string TenantId { get; set; } = string.Empty;

        /// <summary>
        /// 路径名
        /// </summary>
        public string Slug { get; set; } = string.Empty;

        /// <summary>
        /// 编码
        /// </summary>
        public string Code { get; set; } = string.Empty;

        /// <inheritdoc />
        public bool IsDeleted { get; set; }

        /// <inheritdoc />
        public DateTimeOffset? DeletedAt { get; set; }
    }

    /// <summary>
    /// 软删除实体，一个索引显式给了名字
    /// </summary>
    [EntityIndex(nameof(TenantId), nameof(Slug), IsUnique = true, Name = "ux_named_record_tenant_id_slug")]
    [EntityIndex(nameof(Slug))]
    private sealed class Named : IEntity<Guid>, ISoftDeletable
    {
        /// <inheritdoc />
        public Guid Id { get; init; }

        /// <summary>
        /// 租户
        /// </summary>
        public string TenantId { get; set; } = string.Empty;

        /// <summary>
        /// 路径名
        /// </summary>
        public string Slug { get; set; } = string.Empty;

        /// <inheritdoc />
        public bool IsDeleted { get; set; }

        /// <inheritdoc />
        public DateTimeOffset? DeletedAt { get; set; }
    }

    /// <summary>
    /// 显式的名字是空串
    /// </summary>
    [EntityIndex(nameof(Code), Name = "")]
    private sealed class EmptyName : IEntity<Guid>
    {
        /// <inheritdoc />
        public Guid Id { get; init; }

        /// <summary>
        /// 编码
        /// </summary>
        public string Code { get; set; } = string.Empty;
    }

    /// <summary>
    /// 显式的名字以数字开头
    /// </summary>
    [EntityIndex(nameof(Code), Name = "1ux_code")]
    private sealed class DigitFirstName : IEntity<Guid>
    {
        /// <inheritdoc />
        public Guid Id { get; init; }

        /// <summary>
        /// 编码
        /// </summary>
        public string Code { get; set; } = string.Empty;
    }

    /// <summary>
    /// 显式的名字带引号
    /// </summary>
    [EntityIndex(nameof(Code), Name = "ux\"code")]
    private sealed class QuotedName : IEntity<Guid>
    {
        /// <inheritdoc />
        public Guid Id { get; init; }

        /// <summary>
        /// 编码
        /// </summary>
        public string Code { get; set; } = string.Empty;
    }

    /// <summary>
    /// 显式的名字 64 个字符
    /// </summary>
    [EntityIndex(nameof(Code), Name = "ux_xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx")]
    private sealed class LongName : IEntity<Guid>
    {
        /// <inheritdoc />
        public Guid Id { get; init; }

        /// <summary>
        /// 编码
        /// </summary>
        public string Code { get; set; } = string.Empty;
    }

    /// <summary>
    /// 显式的名字与另一个推出的名字只差大小写
    /// </summary>
    [EntityIndex(nameof(Code))]
    [EntityIndex(nameof(Slug), Name = "ix_explicitcollision_co")]
    private sealed class ExplicitCollision : IEntity<Guid>
    {
        /// <inheritdoc />
        public Guid Id { get; init; }

        /// <summary>
        /// 编码
        /// </summary>
        public string Code { get; set; } = string.Empty;

        /// <summary>
        /// 路径名
        /// </summary>
        public string Slug { get; set; } = string.Empty;
    }

    /// <summary>
    /// 没有列的声明
    /// </summary>
    [EntityIndex]
    private sealed class EmptyDeclaration : IEntity<Guid>
    {
        /// <inheritdoc />
        public Guid Id { get; init; }
    }

    /// <summary>
    /// 列名空白的声明
    /// </summary>
    [EntityIndex(" ")]
    private sealed class BlankProperty : IEntity<Guid>
    {
        /// <inheritdoc />
        public Guid Id { get; init; }
    }

    /// <summary>
    /// 同一列写了两次的声明
    /// </summary>
    [EntityIndex(nameof(Code), nameof(Code))]
    private sealed class RepeatedProperty : IEntity<Guid>
    {
        /// <inheritdoc />
        public Guid Id { get; init; }

        /// <summary>
        /// 编码
        /// </summary>
        public string Code { get; set; } = string.Empty;
    }

    /// <summary>
    /// 引用了不存在的属性的声明
    /// </summary>
    [EntityIndex("Missing")]
    private sealed class UnknownProperty : IEntity<Guid>
    {
        /// <inheritdoc />
        public Guid Id { get; init; }
    }

    /// <summary>
    /// 两列缩写相同（<c>TenantId</c> 与 <c>TemplateId</c> 都是 <c>TeId</c>），索引同名
    /// </summary>
    [EntityIndex(nameof(TenantId))]
    [EntityIndex(nameof(TemplateId))]
    private sealed class CollidingNames : IEntity<Guid>
    {
        /// <inheritdoc />
        public Guid Id { get; init; }

        /// <summary>
        /// 租户
        /// </summary>
        public string TenantId { get; set; } = string.Empty;

        /// <summary>
        /// 模板
        /// </summary>
        public string TemplateId { get; set; } = string.Empty;
    }

    [Fact]
    public void Resolve_AcceptsAMultiTenantUniqueIndexAcrossTenants_OnlyWhenDeclared()
    {
        var index = Assert.Single(EntityIndexes.Resolve(typeof(AcrossTenantsUnique), "Account"));

        Assert.Equal("UX_Account_Co", index.Name);
        Assert.True(index.IsUnique);
        Assert.Equal(["TenantId", "Code"], Assert.Single(EntityIndexes.Resolve(typeof(TenantScopedUnique), "Account"), static i => i.IsUnique).Properties);
    }

    /// <summary>
    /// 多租户实体的唯一索引不含租户
    /// </summary>
    [EntityIndex(nameof(Code), IsUnique = true)]
    private sealed class TenantlessUnique : IEntity<Guid>, IMultiTenant
    {
        /// <inheritdoc />
        public Guid Id { get; init; }

        /// <inheritdoc />
        public string TenantId { get; set; } = string.Empty;

        /// <summary>
        /// 编码
        /// </summary>
        public string Code { get; set; } = string.Empty;
    }

    /// <summary>
    /// 多租户实体的唯一索引含租户
    /// </summary>
    [EntityIndex(nameof(TenantId), nameof(Code), IsUnique = true)]
    [EntityIndex(nameof(Code))]
    private sealed class TenantScopedUnique : IEntity<Guid>, IMultiTenant
    {
        /// <inheritdoc />
        public Guid Id { get; init; }

        /// <inheritdoc />
        public string TenantId { get; set; } = string.Empty;

        /// <summary>
        /// 编码
        /// </summary>
        public string Code { get; set; } = string.Empty;
    }

    /// <summary>
    /// 多租户实体显式声明跨租户唯一
    /// </summary>
    [EntityIndex(nameof(Code), IsUnique = true, AcrossTenants = true)]
    private sealed class AcrossTenantsUnique : IEntity<Guid>, IMultiTenant
    {
        /// <inheritdoc />
        public Guid Id { get; init; }

        /// <inheritdoc />
        public string TenantId { get; set; } = string.Empty;

        /// <summary>
        /// 编码
        /// </summary>
        public string Code { get; set; } = string.Empty;
    }

    /// <summary>
    /// 含租户的唯一索引又声明跨租户
    /// </summary>
    [EntityIndex(nameof(TenantId), nameof(Code), IsUnique = true, AcrossTenants = true)]
    private sealed class AcrossTenantsWithTenant : IEntity<Guid>, IMultiTenant
    {
        /// <inheritdoc />
        public Guid Id { get; init; }

        /// <inheritdoc />
        public string TenantId { get; set; } = string.Empty;

        /// <summary>
        /// 编码
        /// </summary>
        public string Code { get; set; } = string.Empty;
    }

    /// <summary>
    /// 平台实体声明跨租户
    /// </summary>
    [EntityIndex(nameof(Code), IsUnique = true, AcrossTenants = true)]
    private sealed class AcrossTenantsOnPlatformEntity : IEntity<Guid>
    {
        /// <inheritdoc />
        public Guid Id { get; init; }

        /// <summary>
        /// 编码
        /// </summary>
        public string Code { get; set; } = string.Empty;
    }

    /// <summary>
    /// 同一列既声明唯一又声明普通索引
    /// </summary>
    [EntityIndex(nameof(Code))]
    [EntityIndex(nameof(Code), IsUnique = true)]
    private sealed class SameColumns : IEntity<Guid>
    {
        /// <inheritdoc />
        public Guid Id { get; init; }

        /// <summary>
        /// 编码
        /// </summary>
        public string Code { get; set; } = string.Empty;
    }
}
