// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions;

/// <summary>
/// 把实体上的 <see cref="EntityIndexAttribute"/> 解析成 Provider 要建的索引
/// </summary>
/// <remarks>
/// <para>Provider 共用：SqlSugar 与 EF Core 都经它取得索引，名字与列在两边一致</para>
/// <para>命名：<c>IX_</c>（唯一为 <c>UX_</c>）+ 表名 + 每列一段缩写，以下划线连接，如 <c>UX_MessageTranslation_Ke_Lo</c>。缩写取属性名每个词的前两个字符（<c>TenantId → TeId</c>、<c>NextFireAt → NeFiAt</c>）；词从首字符、小写或数字之后的大写字母、连续大写里后跟小写的那个大写字母开始，下划线只分词不计入。表名里字母、数字、下划线以外的字符（如架构名的点）换成下划线。全名不超过 <see cref="MaxNameLength"/>（PostgreSQL 的标识符上限；MySQL 64、SQL Server 128 都容得下），超过不截断、直接报错——PostgreSQL 会静默截断超长的名字，下一次建表按全名查不到已有索引，再建就撞名。声明里给了 <see cref="EntityIndexAttribute.Name"/> 时用它，不推（ADR-0249）：字母开头、只含 ASCII 字母、数字与下划线，长度上限相同——这样的名字在五种数据库上都不必加引号</para>
/// <para>软删除：实体实现 <see cref="ISoftDeletable"/> 时，唯一索引是只约束未删除行的部分唯一索引（<see cref="EntityIndex.ExcludesDeleted"/>）：列就是声明的列，条件 <c>IsDeleted = false</c> 由 Provider 按数据库方言写出；未删除的行之间唯一，已删除的行不受约束，同一业务键删除、重建、再删除任意多次都不冲突。声明的列里显式写了 <c>IsDeleted</c> 时不加条件，是普通唯一索引（同一业务键最多一行已删除）——不支持部分索引的数据库上要唯一约束，只能这样显式选择。PostgreSQL、SQLite、SQL Server 写成带条件的索引，SqlSugar 在 MySQL（8.0.13 起）与 Oracle 上写成函数索引（ADR-0249），其余数据库上 Provider 在启动时失败（<see cref="PersistenceErrors.NotSupported"/>）</para>
/// <para>多租户：实体实现 <see cref="IMultiTenant"/> 时，唯一索引的列必须含 <c>TenantId</c>，撞键只发生在同一租户里；确实要跨租户唯一的显式声明 <see cref="EntityIndexAttribute.AcrossTenants"/>，接受撞键告诉调用方别的租户已有这个键（ADR-0198）</para>
/// <para>写入撞上唯一索引：关系型 Provider 在写入失败后核对，按 <see cref="PersistenceErrors.UniqueKeyConflict"/> 报告，工作单元随后只能回滚</para>
/// <para>声明错误在 Provider 建模或建表时以 <see cref="InvalidOperationException"/> 报出：没有列、列名空白或重复、列不是公开实例属性、显式的名字不合法、名字超长、同一实体两个索引同名或同列</para>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class EntityIndexes
{
    /// <summary>
    /// 索引名的最大长度：63
    /// </summary>
    public const int MaxNameLength = 63;

    /// <summary>
    /// 实体声明的全部索引，按名字排序
    /// </summary>
    /// <remarks>
    /// 没有声明返回空列表。<paramref name="table"/> 是 Provider 映射出的表名，参与索引名
    /// </remarks>
    /// <param name="entityType">实体类型；基类上的声明也算</param>
    /// <param name="table">Provider 映射出的表名</param>
    /// <returns>解析后的索引，按名字排序；没有声明时为空列表</returns>
    /// <exception cref="InvalidOperationException">声明不合法</exception>
    public static IReadOnlyList<EntityIndex> Resolve([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] Type entityType, string table)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        var declared = entityType.GetCustomAttributes<EntityIndexAttribute>(inherit: true).ToList();
        // 没有声明索引：什么都不用建
        if (declared.Count == 0)
        {
            return [];
        }

        // 软删除与多租户决定下面唯一索引的规则，先查清楚
        var softDeletable = typeof(ISoftDeletable).IsAssignableFrom(entityType);
        var multiTenant = typeof(IMultiTenant).IsAssignableFrom(entityType);
        var resolved = new List<EntityIndex>(declared.Count);
        // 名字按不区分大小写去重：PostgreSQL 把不加引号的索引名折成小写，只差大小写的两个名字在那里是同一个
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var columnSets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var declaration in declared)
        {
            // 逐条声明：先校验列，再定名字，然后检查唯一性规则与重复
            Validate(entityType, declaration.Properties);
            var name = declaration.Name is { } given ? ExplicitName(entityType, given) : NameOf(table, declaration.Properties, declaration.IsUnique);
            // 超过标识符长度上限：直接报错，不截断；提示按名字是推出来的还是显式写的区分
            if (name.Length > MaxNameLength)
            {
                throw new InvalidOperationException(declaration.Name is null
                    ? $"Index '{name}' of entity '{entityType.FullName}' is longer than {MaxNameLength} characters; shorten the table name or index fewer columns."
                    : $"Index '{name}' of entity '{entityType.FullName}' is longer than {MaxNameLength} characters; shorten the name.");
            }

            // 多租户实体的唯一索引要含租户：不含时撞键发生在租户之间，写入失败告诉调用方别的租户已有这个键（ADR-0198）
            // 跨租户唯一只能显式声明，而且只用在确实不含租户的多租户唯一索引上，别处声明说明作者对索引的范围理解有误
            var tenantless = multiTenant && declaration.IsUnique && !declaration.Properties.Contains(nameof(IMultiTenant.TenantId), StringComparer.Ordinal);
            if (declaration.AcrossTenants && !tenantless)
            {
                throw new InvalidOperationException($"Entity '{entityType.FullName}' declares AcrossTenants on index '{name}'; it only applies to a unique index of a multi-tenant entity that does not include 'TenantId'.");
            }

            // 唯一索引不含租户又没有显式声明跨租户：拒绝，避免撞键把别的租户有没有这个键透露出去
            if (tenantless && !declaration.AcrossTenants)
            {
                throw new InvalidOperationException($"The unique index '{name}' of multi-tenant entity '{entityType.FullName}' does not include 'TenantId'; add it, or declare AcrossTenants = true to accept that a conflict tells the caller another tenant already has the key.");
            }

            // 软删除实体的唯一索引只约束未删除的行：删除标记放进条件而不是列，已删除的行不占业务键，同一键可以反复删除
            // 声明里显式写了删除标记的，是应用选择的普通唯一索引（同一键最多一行已删除），不加条件
            var excludesDeleted = declaration.IsUnique && softDeletable && !declaration.Properties.Contains(nameof(ISoftDeletable.IsDeleted), StringComparer.Ordinal);
            List<string> properties = [.. declaration.Properties];
            if (!names.Add(name))
            {
                throw new InvalidOperationException($"Entity '{entityType.FullName}' declares more than one index named '{name}'.");
            }

            // 同一组列只建一个索引：EF Core 按列合并同列的 HasIndex，SqlSugar 却会建两个，两边会不一致（部分唯一索引与同列的普通索引也算同列）
            if (!columnSets.Add(string.Join('\0', properties)))
            {
                throw new InvalidOperationException($"Entity '{entityType.FullName}' declares more than one index on ({string.Join(", ", properties.Select(static p => $"'{p}'"))}).");
            }

            resolved.Add(new EntityIndex(name, properties, declaration.IsUnique, excludesDeleted));
        }

        resolved.Sort(static (left, right) => string.CompareOrdinal(left.Name, right.Name));
        return resolved;
    }

    /// <summary>
    /// 按命名规则推出索引名
    /// </summary>
    /// <remarks>
    /// 前缀、表名（非法字符换成下划线）、各列缩写，以下划线连接；不检查长度
    /// </remarks>
    /// <param name="table">Provider 映射出的表名</param>
    /// <param name="properties">列对应的属性名，按索引的列序</param>
    /// <param name="isUnique">是否唯一索引，决定前缀是 <c>UX_</c> 还是 <c>IX_</c></param>
    /// <returns>推出的索引名</returns>
    internal static string NameOf(string table, IReadOnlyList<string> properties, bool isUnique)
    {
        var builder = new StringBuilder(isUnique ? "UX_" : "IX_");
        foreach (var c in table)
        {
            builder.Append(char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '_');
        }

        // 各列依次追加缩写，列序不同名字也不同
        foreach (var property in properties)
        {
            builder.Append('_');
            AppendAbbreviation(builder, property);
        }

        return builder.ToString();
    }

    /// <summary>
    /// 校验显式给出的索引名
    /// </summary>
    /// <remarks>
    /// 名字原样拼进建索引的语句（PostgreSQL、SQLite 加引号，MySQL、Oracle 不加），所以只收在各数据库上都不必转义的标识符：字母开头，只含 ASCII 字母、数字与下划线；不检查长度
    /// </remarks>
    /// <param name="entityType">实体类型，只用于错误消息</param>
    /// <param name="name">声明里写的索引名</param>
    /// <returns>校验通过的索引名，原样返回</returns>
    internal static string ExplicitName(Type entityType, string name)
    {
        // 空名、非字母开头或含别的字符：各数据库不能都原样接受，拒绝
        if (name.Length == 0 || !char.IsAsciiLetter(name[0]) || !name.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_'))
        {
            throw new InvalidOperationException($"Entity '{entityType.FullName}' declares an index named '{name}'; an explicit name starts with a letter and contains only ASCII letters, digits and underscores.");
        }

        return name;
    }

    /// <summary>
    /// 校验一个声明的列
    /// </summary>
    /// <param name="entityType">实体类型</param>
    /// <param name="properties">声明里写的属性名</param>
    private static void Validate([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] Type entityType, IReadOnlyList<string> properties)
    {
        // 一列都没写：不成其为索引
        if (properties.Count == 0)
        {
            throw new InvalidOperationException($"Entity '{entityType.FullName}' declares an index without properties.");
        }

        // 逐列检查：不能是空白、不能重复、必须是实体上的公开实例属性
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in properties)
        {
            if (string.IsNullOrWhiteSpace(property))
            {
                throw new InvalidOperationException($"Entity '{entityType.FullName}' declares an index with a blank property name.");
            }

            if (!seen.Add(property))
            {
                throw new InvalidOperationException($"Entity '{entityType.FullName}' declares an index that repeats property '{property}'.");
            }

            if (entityType.GetProperty(property, BindingFlags.Public | BindingFlags.Instance) is null)
            {
                throw new InvalidOperationException($"Entity '{entityType.FullName}' declares an index on '{property}', which is not a public instance property.");
            }
        }
    }

    /// <summary>
    /// 追加属性名的缩写：每个词的前两个字符
    /// </summary>
    /// <param name="builder">输出</param>
    /// <param name="property">属性名</param>
    private static void AppendAbbreviation(StringBuilder builder, string property)
    {
        // 当前词已经读过的字符数，到 2 之后的字符不再追加
        var taken = 0;
        for (var index = 0; index < property.Length; index++)
        {
            var c = property[index];
            // 下划线分词：本身不写进名字，后面的字符算新词
            if (c == '_')
            {
                taken = 0;
                continue;
            }

            // 大写开头的新词：重新从第一个字符数起
            if (index > 0 && StartsWord(property, index))
            {
                taken = 0;
            }

            // 每个词只留前两个字符，控制名字长度
            if (taken < 2)
            {
                builder.Append(c);
            }

            taken++;
        }
    }

    /// <summary>
    /// 该位置的字符是否开始一个新词
    /// </summary>
    /// <remarks>
    /// 大写字母跟在非大写字符之后（<c>tenantId</c> 的 <c>I</c>），或在连续大写里后跟小写（<c>HTTPServer</c> 的 <c>S</c>）
    /// </remarks>
    /// <param name="property">属性名</param>
    /// <param name="index">字符位置，从 1 起；首字符不经这里判断</param>
    /// <returns>是新词的开头为真</returns>
    private static bool StartsWord(string property, int index)
    {
        // 只有大写字母才可能开始新词
        if (!char.IsUpper(property[index]))
        {
            return false;
        }

        return !char.IsUpper(property[index - 1]) || (index + 1 < property.Length && char.IsLower(property[index + 1]));
    }
}
