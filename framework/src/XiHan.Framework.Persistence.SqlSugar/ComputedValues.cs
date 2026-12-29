// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Linq.Expressions;
using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 按条件更新里由当前行算出的值
/// </summary>
/// <remarks>
/// 表达式交给 SqlSugar 翻译前后要补的几处，以及各列写出的次序
/// </remarks>
internal static class ComputedValues
{
    /// <summary>
    /// 排出各列写进 <c>SET</c> 的次序
    /// </summary>
    /// <remarks>
    /// 表达式读到的都是改之前的值。MySQL 的单表更新从左到右逐列赋值，后面的表达式读到前面刚写的新值，所以读某一列的要排在改这一列之前；别的数据库不分先后，同样排法没有影响。几列互相读（如交换两列）时在 MySQL 上排不出来，抛出 <see cref="NotSupportedException"/>，不写出错的值
    /// </remarks>
    /// <param name="columns">由当前行算出的列</param>
    /// <param name="dbType">命令所在连接的数据库类型</param>
    /// <returns>排好次序的列</returns>
    public static List<(string Property, LambdaExpression Selector, LambdaExpression Value)> InWriteOrder(List<(string Property, LambdaExpression Selector, LambdaExpression Value)> columns, DbType dbType)
    {
        ArgumentNullException.ThrowIfNull(columns);
        // 只有一列：没有先后
        if (columns.Count < 2)
        {
            return columns;
        }

        var remaining = columns.ConvertAll(static column => (Column: column, Reads: Reads(column.Value)));
        var ordered = new List<(string Property, LambdaExpression Selector, LambdaExpression Value)>(columns.Count);
        while (remaining.Count > 0)
        {
            // 剩下的里没有别的列要读它：现在写不影响谁
            var next = remaining.FindIndex(candidate => !remaining.Exists(other => !string.Equals(other.Column.Property, candidate.Column.Property, StringComparison.Ordinal) && other.Reads.Contains(candidate.Column.Property)));
            if (next < 0)
            {
                // 剩下的互相读：逐列赋值的数据库写不对
                if (AssignsInSequence(dbType))
                {
                    throw new NotSupportedException($"{dbType} assigns columns from left to right, so an update whose columns read each other ({string.Join(", ", remaining.Select(static item => item.Column.Property))}) cannot see the values before the update. Split it into separate updates.");
                }

                next = 0;
            }

            ordered.Add(remaining[next].Column);
            remaining.RemoveAt(next);
        }

        return ordered;
    }

    /// <summary>
    /// 把算新值的表达式改写成 SqlSugar 翻译得对的等价形式
    /// </summary>
    /// <remarks>
    /// 判空与逻辑非同查询条件一样先经 <see cref="NullableComparisonRewriter"/>；结果是布尔的写成 <c>CASE WHEN … THEN 1 ELSE 0 END</c>，SQL Server 与 Oracle 不接受把比较直接赋给列
    /// </remarks>
    /// <param name="value">以实体为参数的表达式</param>
    /// <returns>改写后的表达式</returns>
    public static LambdaExpression Normalize(LambdaExpression value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var rewritten = NullableComparisonRewriter.Rewrite(value);
        return Expression.Lambda(value.Type, AsValue(rewritten.Body), rewritten.Parameters);
    }

    /// <summary>
    /// 校正表达式里值的参数
    /// </summary>
    /// <remarks>
    /// SqlSugar 只在与列直接比较时套用列的转换器，写在分支里的时刻按原样传：SQL Server 去掉偏移后存错时刻，SQLite 存成另一种文本。空值不带类型，PostgreSQL 与 Oracle 拒绝把文本型的空值与别的类型放在同一个 <c>CASE</c> 里
    /// </remarks>
    /// <param name="parameter">表达式带进来的参数</param>
    /// <param name="target">要写的列的类型，不含可空</param>
    /// <param name="dbType">命令所在连接的数据库类型</param>
    public static void Align(SugarParameter parameter, Type target, DbType dbType)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        // 时刻：按列的转换器换成 UTC
        if (parameter.Value is DateTimeOffset || parameter.DbType == System.Data.DbType.DateTimeOffset)
        {
            var converter = dbType == DbType.SqlServer ? new SqlServerDateTimeOffsetConverter() : new DateTimeOffsetConverter();
            var converted = converter.ParameterConverter<DateTimeOffset?>(parameter.Value!, 0);
            parameter.Value = converted.Value;
            parameter.DbType = converted.DbType;
            return;
        }

        // 有值的参数类型都对，只看空值
        if (parameter.Value is not (null or DBNull))
        {
            return;
        }

        // 字面量空值没有类型，SqlSugar 当成文本：按要写的列给类型
        if (target != typeof(string) && parameter.DbType is System.Data.DbType.AnsiString or System.Data.DbType.String)
        {
            parameter.DbType = new SugarParameter(parameter.ParameterName, null, target.IsEnum ? typeof(long) : target).DbType;
        }

        // Oracle 上数值里只有无符号整数会把类型交给驱动，别的仍按文本传；空值用哪种数值类型都一样
        if (dbType == DbType.Oracle && parameter.DbType is System.Data.DbType.Byte or System.Data.DbType.SByte or System.Data.DbType.Int16 or System.Data.DbType.Int32 or System.Data.DbType.Int64 or System.Data.DbType.Single or System.Data.DbType.Double or System.Data.DbType.Decimal)
        {
            parameter.DbType = System.Data.DbType.UInt64;
        }
    }

    /// <summary>
    /// 数据库是不是从左到右逐列赋值
    /// </summary>
    /// <param name="dbType">数据库类型</param>
    /// <returns>MySQL 与按它的方式赋值的数据库为真</returns>
    private static bool AssignsInSequence(DbType dbType) => dbType is DbType.MySql or DbType.MySqlConnector or DbType.PolarDB or DbType.OceanBase or DbType.GoldenDB;

    /// <summary>
    /// 把结果是布尔的表达式写成取值的形式
    /// </summary>
    /// <param name="expression">表达式</param>
    /// <returns>可以赋给列的表达式；结果不是布尔的原样返回</returns>
    private static Expression AsValue(Expression expression)
    {
        // 不是布尔，或不含列（SqlSugar 直接写成参数；包成 CASE 时它会把两个分支写成同一个值）
        if ((Nullable.GetUnderlyingType(expression.Type) ?? expression.Type) != typeof(bool) || !RowReferences.In(expression).Any)
        {
            return expression;
        }

        return expression switch
        {
            // 分支里也可能是比较：逐个分支处理
            ConditionalExpression branch => Expression.Condition(branch.Test, AsValue(branch.IfTrue), AsValue(branch.IfFalse), branch.Type),
            // bool 到 bool?：处理里面的，再转回来
            UnaryExpression { NodeType: ExpressionType.Convert } convert when convert.Operand.Type == typeof(bool) => Expression.Convert(AsValue(convert.Operand), convert.Type),
            // 可空布尔列与取缺省值本来就是值
            _ when expression.Type == typeof(bool?) || expression.NodeType == ExpressionType.Coalesce => expression,
            _ => Expression.Condition(expression, Expression.Constant(true), Expression.Constant(false)),
        };
    }

    /// <summary>
    /// 表达式读了当前行的哪些属性
    /// </summary>
    /// <param name="value">以实体为参数的表达式</param>
    /// <returns>属性名</returns>
    private static HashSet<string> Reads(LambdaExpression value) => RowReferences.In(value.Body).Properties;

    /// <summary>
    /// 收集表达式里对当前行的引用
    /// </summary>
    private sealed class RowReferences : ExpressionVisitor
    {
        /// <summary>
        /// 直接取自当前行的属性名
        /// </summary>
        public HashSet<string> Properties { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// 是否引用了当前行
        /// </summary>
        public bool Any { get; private set; }

        /// <summary>
        /// 收集一个表达式
        /// </summary>
        /// <param name="expression">要看的表达式</param>
        /// <returns>收集到的引用</returns>
        public static RowReferences In(Expression expression)
        {
            var references = new RowReferences();
            references.Visit(expression);
            return references;
        }

        /// <inheritdoc />
        protected override Expression VisitParameter(ParameterExpression node)
        {
            Any = true;
            return node;
        }

        /// <inheritdoc />
        protected override Expression VisitMember(MemberExpression node)
        {
            // 泛型代码按接口取属性时，参数外面包着一层转换
            if (node.Expression is ParameterExpression or UnaryExpression { NodeType: ExpressionType.Convert, Operand: ParameterExpression })
            {
                Properties.Add(node.Member.Name);
            }

            return base.VisitMember(node);
        }
    }
}
