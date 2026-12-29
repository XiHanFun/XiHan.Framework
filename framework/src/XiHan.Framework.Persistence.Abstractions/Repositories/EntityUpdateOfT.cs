// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Repositories;

/// <summary>
/// 按条件更新要改的列
/// </summary>
/// <remarks>
/// 逐列给出，值是常量或由当前行算出的表达式。由仓储维护的列（标识、租户、创建时间、修改时间、并发戳、删除标记与删除时间）不能设置
/// </remarks>
/// <typeparam name="TEntity">实体类型</typeparam>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class EntityUpdate<TEntity>
    where TEntity : class
{
    /// <summary>
    /// 由仓储维护、不能设置的属性名
    /// </summary>
    /// <remarks>
    /// 按实体实现的协议得出，每个实体类型只算一次；没有实现的协议不占名字
    /// </remarks>
    private static readonly HashSet<string> _maintained = Maintained();

    /// <summary>
    /// 已设置的属性名，按设置的次序
    /// </summary>
    private readonly List<string> _properties = [];

    /// <summary>
    /// 每一列怎么交给访问者
    /// </summary>
    /// <remarks>
    /// 闭包里带着列的类型，次序与 <see cref="_properties"/> 相同
    /// </remarks>
    private readonly List<Action<IEntityUpdateVisitor<TEntity>>> _columns = [];

    /// <summary>
    /// 已设置的属性名，按设置的次序
    /// </summary>
    public IReadOnlyList<string> Properties => _properties;

    /// <summary>
    /// 把一列改成给定的值
    /// </summary>
    /// <remarks>
    /// 优先于收表达式的重载：第二个参数写 <see langword="null"/> 时按值处理，不会有歧义
    /// </remarks>
    /// <typeparam name="TProperty">列的类型</typeparam>
    /// <param name="property">要改的属性，如 <c>e =&gt; e.Status</c></param>
    /// <param name="value">新值</param>
    /// <returns>当前实例，可以接着设置别的列</returns>
    [OverloadResolutionPriority(1)]
    public EntityUpdate<TEntity> Set<TProperty>(Expression<Func<TEntity, TProperty>> property, TProperty value)
        => Add(property, visitor => visitor.SetValue(property, value));

    /// <summary>
    /// 把一列改成由当前行算出的值
    /// </summary>
    /// <typeparam name="TProperty">列的类型</typeparam>
    /// <param name="property">要改的属性，如 <c>e =&gt; e.Attempts</c></param>
    /// <param name="value">算出新值的表达式，如 <c>e =&gt; e.Attempts + 1</c>；读到的都是改之前的值</param>
    /// <returns>当前实例，可以接着设置别的列</returns>
    public EntityUpdate<TEntity> Set<TProperty>(Expression<Func<TEntity, TProperty>> property, Expression<Func<TEntity, TProperty>> value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return Add(property, visitor => visitor.SetExpression(property, value));
    }

    /// <summary>
    /// 按设置的次序把每一列交给访问者
    /// </summary>
    /// <param name="visitor">接收各列的访问者</param>
    public void Accept(IEntityUpdateVisitor<TEntity> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        foreach (var column in _columns)
        {
            column(visitor);
        }
    }

    /// <summary>
    /// 核对属性能不能设置并记下这一列
    /// </summary>
    /// <param name="property">要改的属性</param>
    /// <param name="column">怎么把这一列交给访问者</param>
    /// <returns>当前实例</returns>
    private EntityUpdate<TEntity> Add(LambdaExpression property, Action<IEntityUpdateVisitor<TEntity>> column)
    {
        ArgumentNullException.ThrowIfNull(property);
        // 只认直接取实体自己的属性：取嵌套属性、带类型转换或运算的都对不上一列
        if (property.Body is not MemberExpression { Member: PropertyInfo { CanWrite: true } member } access || !IsEntity(access.Expression))
        {
            throw new ArgumentException($"'{property}' must select a writable property of '{typeof(TEntity).Name}' directly and with its own type, such as 'e => e.Status'.", nameof(property));
        }

        // 由仓储维护的列：设了就绕过审计、租户与并发戳
        if (_maintained.Contains(member.Name))
        {
            throw new ArgumentException($"'{typeof(TEntity).Name}.{member.Name}' is maintained by the repository and cannot be set by a conditional update.", nameof(property));
        }

        // 同一列给两次：数据库不接受，也说不清以哪个为准
        if (_properties.Contains(member.Name))
        {
            throw new ArgumentException($"'{typeof(TEntity).Name}.{member.Name}' is already set by this update.", nameof(property));
        }

        _properties.Add(member.Name);
        _columns.Add(column);
        return this;
    }

    /// <summary>
    /// 表达式是不是实体参数本身
    /// </summary>
    /// <remarks>
    /// 泛型代码按接口取属性时，编译器会在参数外面包一层到接口的转换，同样算
    /// </remarks>
    /// <param name="expression">取属性的对象</param>
    /// <returns>就是实体参数时为真</returns>
    private static bool IsEntity(Expression? expression)
        => expression is ParameterExpression or UnaryExpression { NodeType: ExpressionType.Convert, Operand: ParameterExpression };

    /// <summary>
    /// 按实体实现的协议列出由仓储维护的属性名
    /// </summary>
    /// <returns>不能设置的属性名</returns>
    private static HashSet<string> Maintained()
    {
        var names = new HashSet<string>(StringComparer.Ordinal) { nameof(IEntity<>.Id) };
        // 实现了哪个协议就保护哪些字段；没有实现的，同名属性是应用自己的
        if (typeof(IMultiTenant).IsAssignableFrom(typeof(TEntity)))
        {
            names.Add(nameof(IMultiTenant.TenantId));
        }

        if (typeof(IHasCreationTime).IsAssignableFrom(typeof(TEntity)))
        {
            names.Add(nameof(IHasCreationTime.CreatedAt));
        }

        if (typeof(IHasModificationTime).IsAssignableFrom(typeof(TEntity)))
        {
            names.Add(nameof(IHasModificationTime.ModifiedAt));
        }

        if (typeof(IHasConcurrencyStamp).IsAssignableFrom(typeof(TEntity)))
        {
            names.Add(nameof(IHasConcurrencyStamp.ConcurrencyStamp));
        }

        if (typeof(ISoftDeletable).IsAssignableFrom(typeof(TEntity)))
        {
            names.Add(nameof(ISoftDeletable.IsDeleted));
            names.Add(nameof(ISoftDeletable.DeletedAt));
        }

        return names;
    }
}
