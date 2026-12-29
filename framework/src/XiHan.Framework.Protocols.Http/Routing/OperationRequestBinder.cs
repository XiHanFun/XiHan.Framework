// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Buffers;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Http.Routing;

/// <summary>
/// 把 HTTP 请求绑定为 XGI 载荷
/// </summary>
/// <remarks>
/// 一个 JSON 对象，由路由值、JSON 请求体与查询串合并而成。路由值最优先（URL 里的标识就是权威），其次请求体，最后查询串。操作描述带请求的序列化元数据时，路由值与查询串按目标属性的类型写成 JSON 布尔、数字或数组，属性名取序列化名（不分大小写匹配）；没有元数据（插件代理）或找不到属性时按字符串写入，多值写成字符串数组
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class OperationRequestBinder
{
    /// <summary>
    /// 带请求体的方法
    /// </summary>
    /// <remarks>
    /// GET、DELETE 的请求体被忽略
    /// </remarks>
    private static readonly string[] _bodyMethods = ["POST", "PUT", "PATCH"];

    /// <summary>
    /// 绑定
    /// </summary>
    /// <remarks>
    /// 请求体超过 <see cref="HttpProtocolOptions.MaxRequestBodyBytes"/> 时返回 <see cref="HttpErrors.RequestBodyTooLarge"/>，不是 JSON 类型时返回 <see cref="HttpErrors.RequestBodyNotJson"/>，内容不是 JSON 对象时返回 <see cref="KernelErrors.InvalidOperationPayload"/>（ADR-0176）
    /// </remarks>
    /// <param name="httpContext">当前请求</param>
    /// <param name="descriptor">操作描述符</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>合并了路由值、请求体与查询串的 JSON 对象；请求体有问题时为对应的校验失败</returns>
    public static async ValueTask<Result<ReadOnlyMemory<byte>>> BindAsync(HttpContext httpContext, OperationDescriptor descriptor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(descriptor);
        var request = httpContext.Request;
        var properties = PropertiesOf(descriptor.RequestInfo);
        // 记下写过的字段：路由、请求体、查询串依次写，先写的生效
        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var buffer = new ArrayBufferWriter<byte>();
        var maxBody = httpContext.RequestServices.GetService<HttpProtocolOptions>()?.MaxRequestBodyBytes ?? HttpProtocolOptions.DefaultMaxRequestBodyBytes;
        // 第一步：读请求体，没有请求体也是正常情况
        var body = await ReadBodyAsync(httpContext, descriptor, maxBody, cancellationToken).ConfigureAwait(false);
        // 请求体超过上限或不是 JSON 类型：原样返回失败
        if (!body.TryGetValue(out var parsed))
        {
            return body.Error!;
        }

        using var document = parsed.TryGetValue(out var present) ? present : null;
        if (document is not null && document.RootElement.ValueKind != JsonValueKind.Object)
        {
            // 请求体不是对象是根上的错误，reason 写根路径（RFC-0011 规则 2，ADR-0235）
            return Error.Validation(KernelErrors.InvalidOperationPayload, KernelMessages.InvalidOperationPayload, MessageArguments.Of(("id", descriptor.Id), ("reason", "$")));
        }

        // 第二步：把三个来源合并写成一个 JSON 对象
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            // 路由值最优先：URL 里的标识就是权威，不让请求体覆盖它
            foreach (var (name, value) in request.RouteValues)
            {
                // 可选的路由参数没有给值：当作没有这个字段
                if (value is null)
                {
                    continue;
                }

                var property = properties.GetValueOrDefault(name);
                // 能对上属性时用它的序列化名，大小写不同也算同一个字段
                if (written.Add(property?.Name ?? name))
                {
                    WriteValues(writer, property?.Name ?? name, [Convert.ToString(value, CultureInfo.InvariantCulture)], property, descriptor.RequestInfo);
                }
            }

            // 请求体次之：原样写出，路由里已经给过的字段跳过
            if (document is not null)
            {
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (written.Add(property.Name))
                    {
                        property.WriteTo(writer);
                    }
                }
            }

            // 查询串最后：按目标属性类型写，单值写到集合属性时也写成数组
            foreach (var (name, values) in request.Query)
            {
                var property = properties.GetValueOrDefault(name);
                // 路由或请求体已经给过的字段，查询串不再覆盖
                if (written.Add(property?.Name ?? name))
                {
                    WriteValues(writer, property?.Name ?? name, [.. values], property, descriptor.RequestInfo);
                }
            }

            writer.WriteEndObject();
        }

        return Result.Success(buffer.WrittenMemory);
    }

    /// <summary>
    /// 请求类型的属性按序列化名索引（不分大小写）
    /// </summary>
    /// <remarks>
    /// 没有元数据或不是对象类型时为空表
    /// </remarks>
    /// <param name="requestInfo">请求类型的序列化元数据；没有时为 <see langword="null"/></param>
    /// <returns>序列化名到属性的表</returns>
    private static Dictionary<string, JsonPropertyInfo> PropertiesOf(JsonTypeInfo? requestInfo)
    {
        var properties = new Dictionary<string, JsonPropertyInfo>(StringComparer.OrdinalIgnoreCase);
        // 没有元数据时不知道属性类型，来自 URL 的值一律按字符串写
        if (requestInfo is not { Kind: JsonTypeInfoKind.Object })
        {
            return properties;
        }

        foreach (var property in requestInfo.Properties)
        {
            properties.TryAdd(property.Name, property);
        }

        return properties;
    }

    /// <summary>
    /// 写一个来自路由或查询串的字段
    /// </summary>
    /// <remarks>
    /// 集合属性写数组，标量属性写单值（多值且目标不是集合时保留数组，让反序列化报出类型不符）
    /// </remarks>
    /// <param name="writer">JSON 写入器</param>
    /// <param name="name">写出的字段名</param>
    /// <param name="values">字段的全部取值</param>
    /// <param name="property">目标属性；请求类型里没有这个字段时为 <see langword="null"/></param>
    /// <param name="requestInfo">请求类型的序列化元数据；没有时为 <see langword="null"/></param>
    private static void WriteValues(Utf8JsonWriter writer, string name, string?[] values, JsonPropertyInfo? property, JsonTypeInfo? requestInfo)
    {
        writer.WritePropertyName(name);
        var elementType = property is null ? null : ElementTypeOf(property.PropertyType, requestInfo);
        // 目标是集合，或者同名参数给了多次：写成数组
        if (elementType is not null || values.Length > 1)
        {
            writer.WriteStartArray();
            foreach (var value in values)
            {
                WriteScalar(writer, value, elementType);
            }

            writer.WriteEndArray();
            return;
        }

        WriteScalar(writer, values.Length == 0 ? null : values[0], property?.PropertyType);
    }

    /// <summary>
    /// 集合属性的元素类型（字符串不算集合）
    /// </summary>
    /// <remarks>
    /// 元数据解析不了时返回 null，按标量处理
    /// </remarks>
    /// <param name="propertyType">属性类型</param>
    /// <param name="requestInfo">请求类型的序列化元数据；没有时为 <see langword="null"/></param>
    /// <returns>元素类型；不是集合时为 <see langword="null"/></returns>
    private static Type? ElementTypeOf(Type propertyType, JsonTypeInfo? requestInfo)
    {
        // 字符串虽然可枚举但按一个值处理
        if (propertyType == typeof(string) || requestInfo is null)
        {
            return null;
        }

        try
        {
            // 元素类型取自同一序列化上下文的元数据：源生成上下文登记了属性类型，就能拿到集合的元素类型，不需要反射
            var info = requestInfo.Options.GetTypeInfo(propertyType);
            return info.Kind == JsonTypeInfoKind.Enumerable ? info.ElementType : null;
        }
        catch (NotSupportedException)
        {
            // 上下文没有登记这个类型：按标量处理
            return null;
        }
    }

    /// <summary>
    /// 按目标类型写一个文本值
    /// </summary>
    /// <remarks>
    /// 布尔、整数、浮点与数值枚举写 JSON 字面量，解析不了或其他类型写字符串（交给反序列化报错或按字符串处理）
    /// </remarks>
    /// <param name="writer">JSON 写入器</param>
    /// <param name="value">文本值；没有值时为 <see langword="null"/></param>
    /// <param name="targetType">目标类型；未知时为 <see langword="null"/>，按字符串写</param>
    private static void WriteScalar(Utf8JsonWriter writer, string? value, Type? targetType)
    {
        // 没有值：写成 JSON 的 null
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        // 可空类型按它包着的类型判断
        var type = targetType is null ? null : Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (type == typeof(bool) && bool.TryParse(value, out var flag))
        {
            writer.WriteBooleanValue(flag);
        }
        else if (IsInteger(type) && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer))
        {
            writer.WriteNumberValue(integer);
        }
        else if (IsInteger(type) && ulong.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var unsigned))
        {
            // 超出 long 范围的正整数再按 ulong 试一次
            writer.WriteNumberValue(unsigned);
        }
        else if (type == typeof(decimal) && decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            writer.WriteNumberValue(number);
        }
        else if (type == typeof(double) && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var real) && double.IsFinite(real))
        {
            // 浮点按自己的类型解析：经 decimal 会把极小的数归零、放不下极大的数；非数与无穷不是合法的 JSON 数值
            writer.WriteNumberValue(real);
        }
        else if (type == typeof(float) && float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var single) && float.IsFinite(single))
        {
            // 单精度同理，超出单精度范围的留成文本
            writer.WriteNumberValue(single);
        }
        else if (type is { IsEnum: true } && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ordinal))
        {
            // 枚举的数值写成数字，名称写成字符串（只有带字符串枚举转换器的上下文能读）
            writer.WriteNumberValue(ordinal);
        }
        else
        {
            // 类型未知、本来就是文本，或者解析不了：留给反序列化去判断
            writer.WriteStringValue(value);
        }
    }

    /// <summary>
    /// 是否整数类型
    /// </summary>
    /// <param name="type">目标类型；未知时为 <see langword="null"/></param>
    /// <returns>整数类型为真</returns>
    private static bool IsInteger(Type? type)
        => type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte)
            || type == typeof(uint) || type == typeof(ulong) || type == typeof(ushort) || type == typeof(sbyte);

    /// <summary>
    /// 读取并解析 JSON 请求体
    /// </summary>
    /// <remarks>
    /// 无请求体的方法或空请求体无值；超过上限、不是 JSON 类型返回失败；内容不是合法 JSON 时交回一个非对象的文档，由调用方统一报载荷不合法
    /// </remarks>
    /// <param name="httpContext">当前请求</param>
    /// <param name="descriptor">操作描述符</param>
    /// <param name="maxBody">请求体的上限，单位字节</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>解析出的文档，由调用方释放；没有请求体时无值</returns>
    private static async ValueTask<Result<Maybe<JsonDocument>>> ReadBodyAsync(HttpContext httpContext, OperationDescriptor descriptor, long maxBody, CancellationToken cancellationToken)
    {
        var request = httpContext.Request;
        // 不带请求体的方法，或声明了长度为 0：没有请求体
        if (!_bodyMethods.Contains(request.Method, StringComparer.OrdinalIgnoreCase) || request.ContentLength == 0)
        {
            return Maybe.None<JsonDocument>();
        }

        // 先看声明：类型不是 JSON 或长度超限都不读请求体。text/plain 与表单是浏览器跨站也能发的简单请求，不能用来调用操作
        if (request.ContentType is { } contentType && !IsJson(contentType))
        {
            return NotJson(descriptor, contentType);
        }

        // 限长读取与 MCP、CloudEvents 入口共用：声明的长度超限不读，没有声明的边读边计数
        var read = await HttpInvocation.ReadBodyAsync(httpContext, maxBody, cancellationToken).ConfigureAwait(false);
        if (!read.TryGetValue(out var bytes))
        {
            return TooLarge(descriptor, maxBody);
        }

        // 没有声明长度、读完才知道是空的：同样没有请求体
        if (bytes.Length == 0)
        {
            return Maybe.None<JsonDocument>();
        }

        // 有内容却没有声明类型：同样不是 JSON 请求
        if (request.ContentType is null)
        {
            return NotJson(descriptor, string.Empty);
        }

        try
        {
            return Maybe.Some(JsonDocument.Parse(bytes));
        }
        catch (JsonException)
        {
            // 非 JSON 的请求体按"不是对象"处理：交给调用方统一产出载荷不合法错误
            return Maybe.Some(JsonDocument.Parse("\"invalid\""u8.ToArray()));
        }
    }

    /// <summary>
    /// 是否 JSON 的媒体类型
    /// </summary>
    /// <remarks>
    /// <c>application/json</c> 或 <c>+json</c> 结尾的类型（如 <c>application/merge-patch+json</c>），不分大小写，忽略参数
    /// </remarks>
    /// <param name="contentType">内容类型，可带参数</param>
    /// <returns>是 JSON 为真</returns>
    private static bool IsJson(string contentType)
    {
        // 先去掉 charset 这类参数再比较
        var mediaType = contentType.AsSpan();
        var separator = mediaType.IndexOf(';');
        mediaType = (separator >= 0 ? mediaType[..separator] : mediaType).Trim();
        return mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || (mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase) && mediaType.IndexOf('/') > 0);
    }

    /// <summary>
    /// 请求体超过上限
    /// </summary>
    /// <param name="descriptor">操作描述符</param>
    /// <param name="maxBody">请求体的上限，单位字节</param>
    /// <returns>带操作 ID 与上限的校验失败</returns>
    private static Error TooLarge(OperationDescriptor descriptor, long maxBody)
        => Error.Validation(HttpErrors.RequestBodyTooLarge, HttpMessages.RequestBodyTooLarge, MessageArguments.Of(("id", descriptor.Id), ("max", maxBody)));

    /// <summary>
    /// 请求体不是 JSON
    /// </summary>
    /// <param name="descriptor">操作描述符</param>
    /// <param name="contentType">声明的内容类型；没有声明时为空串</param>
    /// <returns>带操作 ID 与内容类型的校验失败</returns>
    private static Error NotJson(OperationDescriptor descriptor, string contentType)
        => Error.Validation(HttpErrors.RequestBodyNotJson, HttpMessages.RequestBodyNotJson, MessageArguments.Of(("id", descriptor.Id), ("type", contentType)));
}
