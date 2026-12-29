// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using Microsoft.CodeAnalysis;

namespace XiHan.Framework.Kernel.Generators.Json;

/// <summary>
/// 一个属性上折进 Schema 的 DataAnnotations
/// </summary>
/// <remarks>
/// 从属性本身与位置记录的同名主构造参数两处收集（位置记录的注解默认落在参数上）
/// </remarks>
internal sealed class PropertyConstraints
{
    /// <summary>
    /// DataAnnotations 的命名空间
    /// </summary>
    private const string Namespace = "System.ComponentModel.DataAnnotations";

    /// <summary>
    /// 是否 <c>[Required]</c>：进 <c>required</c> 且不允许 null
    /// </summary>
    public bool Required { get; private set; }

    /// <summary>
    /// <c>[Required(AllowEmptyStrings = true)]</c>：字符串不再要求非空
    /// </summary>
    private bool _allowEmptyStrings;

    /// <summary>
    /// 下界的 JSON 数值文本（来自 <c>[Range]</c>）
    /// </summary>
    private string? _minimum;

    /// <summary>
    /// 上界的 JSON 数值文本（来自 <c>[Range]</c>）
    /// </summary>
    private string? _maximum;

    /// <summary>
    /// 下界是否开区间
    /// </summary>
    private bool _minimumExclusive;

    /// <summary>
    /// 上界是否开区间
    /// </summary>
    private bool _maximumExclusive;

    /// <summary>
    /// 最小长度 / 元素数
    /// </summary>
    private long? _minLength;

    /// <summary>
    /// 最大长度 / 元素数
    /// </summary>
    private long? _maxLength;

    /// <summary>
    /// 正则模式（来自 <c>[RegularExpression]</c>）
    /// </summary>
    private string? _pattern;

    /// <summary>
    /// 收集属性与同名主构造参数上的注解
    /// </summary>
    /// <param name="type">声明属性的类型，用来找同名的主构造参数</param>
    /// <param name="property">要收集注解的属性</param>
    /// <returns>汇总后的约束；没有注解时各项都是未设置</returns>
    public static PropertyConstraints Collect(INamedTypeSymbol type, IPropertySymbol property)
    {
        var constraints = new PropertyConstraints();
        // 先读属性自己的注解
        foreach (var attribute in property.GetAttributes())
        {
            constraints.Apply(attribute);
        }

        // 位置记录 record R([Range(1, 9)] int Amount)：注解在参数上，属性是编译器合成的
        var parameter = type.Constructors
            .Where(static c => c.DeclaredAccessibility == Accessibility.Public)
            .SelectMany(static c => c.Parameters)
            .FirstOrDefault(p => string.Equals(p.Name, property.Name, StringComparison.OrdinalIgnoreCase));
        if (parameter is not null)
        {
            foreach (var attribute in parameter.GetAttributes())
            {
                constraints.Apply(attribute);
            }
        }

        return constraints;
    }

    /// <summary>
    /// 把约束关键字并进属性的 Schema 片段（一个 JSON 对象文本）
    /// </summary>
    /// <remarks>
    /// 字符串用长度与模式，数组与集合用元素数
    /// </remarks>
    /// <param name="fragment">属性的 Schema 片段，一个 JSON 对象文本</param>
    /// <param name="propertyType">属性类型，决定长度约束写成字符串长度还是元素个数</param>
    /// <returns>并入约束后的 Schema 片段；没有约束时原样返回</returns>
    public string ApplyTo(string fragment, ITypeSymbol propertyType)
    {
        var isString = propertyType.SpecialType == SpecialType.System_String;
        var isCollection = !isString && (propertyType is IArrayTypeSymbol || (propertyType is INamedTypeSymbol named && IsEnumerable(named)));
        var keywords = new JsonText().StartObject();
        // 上下界各自独立：开区间用 exclusive 开头的关键字
        if (_minimum is not null)
        {
            keywords.Raw(_minimumExclusive ? "exclusiveMinimum" : "minimum", _minimum);
        }

        if (_maximum is not null)
        {
            keywords.Raw(_maximumExclusive ? "exclusiveMaximum" : "maximum", _maximum);
        }

        // [Required] 的字符串默认不接受空串；注解自己给了更大的最小长度就以注解为准
        var minLength = Required && isString && !_allowEmptyStrings ? Math.Max(_minLength ?? 0, 1) : _minLength;
        if (isString || isCollection)
        {
            // 长度约束只对字符串与集合有意义：字符串写 minLength / maxLength，集合写 minItems / maxItems
            if (minLength is { } min)
            {
                keywords.Number(isString ? "minLength" : "minItems", min);
            }

            if (_maxLength is { } max)
            {
                keywords.Number(isString ? "maxLength" : "maxItems", max);
            }
        }

        // 正则只适用于字符串
        if (isString && _pattern is not null)
        {
            keywords.String("pattern", _pattern);
        }

        // 取出刚写好的关键字，去掉外层花括号，准备拼进原片段
        var inner = keywords.EndObject().ToString();
        inner = inner.Substring(1, inner.Length - 2);
        // 没有任何约束：片段保持原样
        if (inner.Length == 0)
        {
            return fragment;
        }

        // 片段是 "{...}"：去掉右花括号后拼接；空片段（任意 JSON）不需要逗号
        var body = fragment.Substring(0, fragment.Length - 1);
        return body.Length > 1 ? body + "," + inner + "}" : body + inner + "}";
    }

    /// <summary>
    /// 按注解类型记录约束
    /// </summary>
    /// <remarks>
    /// 不认识的注解忽略
    /// </remarks>
    /// <param name="attribute">属性或参数上的一个注解</param>
    private void Apply(AttributeData attribute)
    {
        // 按命名空间与元数据名识别，不比显示字符串
        var name = KnownTypes.NameIn(attribute.AttributeClass, Namespace);
        // 不是 DataAnnotations 命名空间的注解：与约束无关
        if (name is null)
        {
            return;
        }

        var arguments = attribute.ConstructorArguments;
        // 按注解种类记录；构造参数的个数或类型对不上时不匹配，当作没有这个注解
        switch (name)
        {
            case "RequiredAttribute":
                Required = true;
                _allowEmptyStrings = Named(attribute, "AllowEmptyStrings") is true;
                break;
            case "RangeAttribute" when arguments.Length == 2 && Number(arguments[0]) is { } low && Number(arguments[1]) is { } high:
                _minimum = low;
                _maximum = high;
                _minimumExclusive = Named(attribute, "MinimumIsExclusive") is true;
                _maximumExclusive = Named(attribute, "MaximumIsExclusive") is true;
                break;
            case "StringLengthAttribute" when arguments.Length == 1 && arguments[0].Value is int maximumLength:
                _maxLength = maximumLength;
                // 最小长度是可选的命名参数，大于 0 才有约束意义
                if (Named(attribute, "MinimumLength") is int minimumLength && minimumLength > 0)
                {
                    _minLength = minimumLength;
                }

                break;
            case "MinLengthAttribute" when arguments.Length == 1 && arguments[0].Value is int minLength:
                _minLength = minLength;
                break;
            case "MaxLengthAttribute" when arguments.Length == 1 && arguments[0].Value is int maxLength:
                _maxLength = maxLength;
                break;
            case "LengthAttribute" when arguments.Length == 2 && arguments[0].Value is int lengthMin && arguments[1].Value is int lengthMax:
                _minLength = lengthMin;
                _maxLength = lengthMax;
                break;
            case "RegularExpressionAttribute" when arguments.Length == 1 && arguments[0].Value is string pattern && pattern.Length > 0:
                _pattern = pattern;
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// 读命名参数的值
    /// </summary>
    /// <param name="attribute">注解</param>
    /// <param name="name">命名参数的名字</param>
    /// <returns>参数的值；没有写这个参数时为 <see langword="null"/></returns>
    private static object? Named(AttributeData attribute, string name)
        => attribute.NamedArguments.FirstOrDefault(a => string.Equals(a.Key, name, StringComparison.Ordinal)).Value.Value;

    /// <summary>
    /// 把 <c>[Range]</c> 的整数或浮点参数写成 JSON 数值文本
    /// </summary>
    /// <remarks>
    /// 其他重载（类型 + 字符串）不折
    /// </remarks>
    /// <param name="constant">注解的构造参数</param>
    /// <returns>JSON 数值文本；不是 int / long / 有限的 double 时为 <see langword="null"/></returns>
    private static string? Number(TypedConstant constant) => constant.Value switch
    {
        int i => i.ToString(CultureInfo.InvariantCulture),
        long l => l.ToString(CultureInfo.InvariantCulture),
        double d when !double.IsNaN(d) && !double.IsInfinity(d) => d.ToString("R", CultureInfo.InvariantCulture),
        _ => null,
    };

    /// <summary>
    /// 是否集合（实现 <c>IEnumerable&lt;T&gt;</c>）
    /// </summary>
    /// <param name="type">要判断的类型</param>
    /// <returns>自身或任一接口是 <c>IEnumerable&lt;T&gt;</c> 为真</returns>
    private static bool IsEnumerable(INamedTypeSymbol type)
    {
        // 类型自身与它的接口都看一遍：自身可能就是 IEnumerable<T>
        foreach (var candidate in Enumerable.Repeat(type, 1).Concat(type.AllInterfaces))
        {
            if (candidate.IsGenericType && candidate.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)
            {
                return true;
            }
        }

        return false;
    }
}
