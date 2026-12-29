// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text;
using System.Text.Json;
using XiHan.Framework.Kernel.Json;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions.CloudEvents;

/// <summary>
/// CloudEvents 1.0 结构化 JSON 编码（<c>application/cloudevents+json</c>）
/// </summary>
/// <remarks>
/// JSON 数据内联在 <c>data</c>，其他数据放在 <c>data_base64</c>，<c>dataschema</c> 有则写成同名的成员（ADR-0305），扩展属性是顶层成员。读取的规则在 RFC-0009「信封」逐条写明（ADR-0283）：文档先过 RFC-0001「JSON 文本」的共同检查，<c>time</c> 只认 RFC 3339 的一条文法，<c>data</c> 与 <c>data_base64</c> 互斥，扩展属性的值是字符串、数字或布尔。写出的文档一定读得回来
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class CloudEventsFormat
{
    /// <summary>
    /// 结构化编码的内容类型
    /// </summary>
    public const string ContentType = "application/cloudevents+json";

    /// <summary>
    /// 文档不写 <c>datacontenttype</c> 而数据在 <c>data_base64</c> 里时的数据内容类型
    /// </summary>
    private const string BinaryDataContentType = "application/octet-stream";

    /// <summary>
    /// 文档不写 <c>datacontenttype</c> 时的数据内容类型
    /// </summary>
    private const string DefaultDataContentType = "application/json";

    /// <summary>
    /// 文档根的路径
    /// </summary>
    private const string RootPath = "$";

    /// <summary>
    /// 严格的 UTF-8 编码
    /// </summary>
    /// <remarks>
    /// 遇到孤立的代理项抛出，不悄悄换成 U+FFFD（ADR-0315）
    /// </remarks>
    private static readonly UTF8Encoding _strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// 编码
    /// </summary>
    /// <remarks>
    /// 写出的文档必须读得回来，写不出这样的文档时抛出携带 <see cref="MessagingErrors.InvalidEnvelope"/> 的 <see cref="FrameworkException"/>：JSON 数据不是合法 JSON，或文档过不了读取一侧的共同检查（RFC-0001「JSON 文本」）——JSON 数据里有重复的成员名、嵌套让文档超过 64 层、字符串里有不成对的代理项转义或不合法的 UTF-8 字节（后者 ADR-0323，以前写成 U+FFFD）；规范属性与扩展属性的字符串值里有孤立的代理项时同样抛出，消息带属性名（ADR-0315，以前写成 U+FFFD）。扩展属性与规范属性同名的信封构造不出来（<see cref="EnvelopeExtensions.ReservedNames"/>，ADR-0298），写出之后的检查照样覆盖整份文档
    /// </remarks>
    /// <param name="envelope">消息信封</param>
    /// <returns>结构化 JSON 文档的 UTF-8 字节</returns>
    public static byte[] Encode(MessageEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        // 字符串属性先核对：序列化器把孤立的代理项写成转义的 U+FFFD，文档过得了写出之后的检查，处理器读到的却是另一个值（RFC-0001「写出与转交」，ADR-0315）
        if (LoneSurrogateAttributeOf(envelope) is { } attribute)
        {
            throw new FrameworkException(MessagingErrors.InvalidEnvelope, $"Envelope '{envelope.Id}' cannot be encoded: attribute '{attribute}' has a lone surrogate.");
        }

        // 规范属性逐个放进文档；时间按往返格式写，保留到 100 纳秒与偏移
        var document = new CloudEventDocument
        {
            SpecVersion = MessageEnvelope.SpecVersion,
            Id = envelope.Id,
            Source = envelope.Source,
            Type = envelope.Type,
            Time = envelope.Time?.ToString("O", CultureInfo.InvariantCulture),
            Subject = envelope.Subject,
            DataSchema = envelope.DataSchema,
            DataContentType = envelope.DataContentType,
        };

        // JSON 数据内联为 data 成员，其他数据按 Base64 放进 data_base64，二者互斥；空数据两者都不写
        if (envelope.Data.Length > 0)
        {
            if (envelope.IsJsonData)
            {
                try
                {
                    using var parsed = JsonDocument.Parse(envelope.Data);
                    document.Data = parsed.RootElement.Clone();
                }
                catch (JsonException exception)
                {
                    // 声明是 JSON 的数据解析不了：内联进去整份文档都会坏，拒绝编码
                    throw new FrameworkException(MessagingErrors.InvalidEnvelope, $"Envelope '{envelope.Id}' declares JSON data, but the data is not valid JSON.", exception);
                }
            }
            else
            {
                document.DataBase64 = Convert.ToBase64String(envelope.Data.Span);
            }
        }

        // 扩展属性是顶层成员，与规范属性平级，经 JsonExtensionData 写出
        if (envelope.Extensions.Count > 0)
        {
            document.Extensions = envelope.Extensions.ToDictionary(
                static e => e.Key,
                static e => JsonSerializer.SerializeToElement(e.Value, MessagingJsonContext.Default.String),
                StringComparer.Ordinal);
        }

        byte[] encoded;
        try
        {
            encoded = JsonSerializer.SerializeToUtf8Bytes(document, MessagingJsonContext.Default.CloudEventDocument);
        }
        catch (JsonException exception)
        {
            // 序列化器自己的深度上限同为 64 层：JSON 数据嵌套到 64 层时文档是 65 层，写不出来
            throw new FrameworkException(MessagingErrors.InvalidEnvelope, Unreadable(envelope), exception);
        }

        // 写出的文档自己过一遍读取一侧的检查：过不了的在发布时就拒绝，不等消费方把它当成无法解码的消息送进死信
        // 能让它过不了的只有调用方给的 JSON 数据（重复成员、不成对的代理项转义）；与规范属性重名的扩展在构造信封时已经拒绝（ADR-0298），
        // 这里仍查整份文档而不只查数据：信封以后多承载一个规范属性而保留名漏了更新，写出的重复成员照样在发布时拦下
        if (JsonText.FindProblem(encoded).TryGetValue(out var problem))
        {
            throw new FrameworkException(
                MessagingErrors.InvalidEnvelope,
                problem.Kind == JsonTextProblemKind.DuplicateMember ? $"Envelope '{envelope.Id}' cannot be encoded: member '{problem.Path}' would appear twice in the document." : Unreadable(envelope));
        }

        // 写出器把数据字符串里不合法的 UTF-8 换成转义的 U+FFFD，上面的检查看不出来，处理器读到的却是另一份数据（ADR-0323）：
        // 写出的文本里有这个转义才回头查原始数据，本来就是 U+FFFD 的字符查过照常写出；属性已经在开头严格核对过，换出来的只可能在数据里
        if (envelope.IsJsonData && encoded.AsSpan().IndexOf(@"\uFFFD"u8) >= 0
            && JsonText.FindProblem(envelope.Data.Span).TryGetValue(out var dataProblem) && dataProblem.Kind == JsonTextProblemKind.InvalidUtf8)
        {
            throw new FrameworkException(MessagingErrors.InvalidEnvelope, Unreadable(envelope));
        }

        return encoded;
    }

    /// <summary>
    /// 字符串里有孤立的代理项的第一个属性
    /// </summary>
    /// <remarks>
    /// 按规范属性在文档里的先后，再按扩展属性的顺序；扩展属性名合文法（ASCII），只查值
    /// </remarks>
    /// <param name="envelope">消息信封</param>
    /// <returns>都能严格编码成 UTF-8 时为 <see langword="null"/>；否则是属性名</returns>
    private static string? LoneSurrogateAttributeOf(MessageEnvelope envelope)
    {
        (string Name, string? Value)[] attributes =
        [
            ("id", envelope.Id),
            ("source", envelope.Source),
            ("type", envelope.Type),
            ("subject", envelope.Subject),
            ("dataschema", envelope.DataSchema),
            ("datacontenttype", envelope.DataContentType),
        ];
        foreach (var (name, value) in attributes)
        {
            // 没有值的属性不写出，不用查；遇到第一个编不出来的就返回它的名字
            if (value is not null && !IsEncodable(value))
            {
                return name;
            }
        }

        // 规范属性都没问题，再查扩展属性的值
        foreach (var (name, value) in envelope.Extensions)
        {
            // 扩展属性一定有值，直接查能否编码
            if (!IsEncodable(value))
            {
                return name;
            }
        }

        return null;
    }

    /// <summary>
    /// 字符串能否严格编码成 UTF-8
    /// </summary>
    /// <remarks>
    /// 编码不成的只有孤立的代理项
    /// </remarks>
    /// <param name="text">要核对的字符串</param>
    /// <returns>能严格编码为真；有孤立的代理项为假</returns>
    private static bool IsEncodable(string text)
    {
        // 只数字节数、不产生输出：严格编码遇到编不出来的字符就抛异常，借它判断
        try
        {
            _strictUtf8.GetByteCount(text);
            return true;
        }
        catch (EncoderFallbackException)
        {
            // 抛了就是有孤立的代理项
            return false;
        }
    }

    /// <summary>
    /// 写出的文档过不了读取一侧语法检查时的异常消息
    /// </summary>
    /// <param name="envelope">写不出的信封</param>
    /// <returns>英文异常消息，带信封 ID 与可能的原因</returns>
    private static string Unreadable(MessageEnvelope envelope)
        => $"Envelope '{envelope.Id}' cannot be encoded: its JSON data is nested too deeply (the document may not exceed {JsonText.MaxDepth} levels) or contains a string that is not valid Unicode.";

    /// <summary>
    /// 解码
    /// </summary>
    /// <remarks>
    /// 文档不合法返回 <see cref="MessagingErrors.InvalidEnvelope"/>（RFC-0009「信封」）：没过 RFC-0001「JSON 文本」的共同检查（不是 JSON、嵌套超过 64 层、字符串不是合法的 Unicode、任何一层有重复的成员名，含 <c>data</c> 内部）；不是 JSON 对象；<c>specversion</c> 不是 <c>1.0</c>；<c>id</c>、<c>source</c>、<c>type</c> 缺失或为空；<c>dataschema</c> 不是字符串或为空（它是信封承载的规范属性，不落进扩展属性，ADR-0305）；<c>time</c> 不合 <see cref="TimestampText"/> 的文法；<c>data</c> 与 <c>data_base64</c> 同时出现；<c>data_base64</c> 不是 Base64；扩展属性名不合文法或是保留名（ADR-0298），或值是对象、数组。
    /// 读出的 <c>time</c> 是 UTC 时刻。文档带 <c>data_base64</c> 而不写 <c>datacontenttype</c> 时数据内容类型是 <c>application/octet-stream</c>，否则缺省 <c>application/json</c>。扩展属性的值：字符串照原样，数字与布尔保留 JSON 原文，<c>null</c> 视为没有这个属性
    /// </remarks>
    /// <param name="json">结构化 JSON 文档的 UTF-8 字节</param>
    /// <returns>解出的信封；文档不合法时返回验证错误，不抛异常</returns>
    public static Result<MessageEnvelope> Decode(ReadOnlyMemory<byte> json)
    {
        // 先过共同的读取检查：重复的成员不取第一个也不取最后一个，整个文档不合法；语法错误只写 $，重复成员写它的路径
        if (JsonText.FindProblem(json.Span).TryGetValue(out var problem))
        {
            return InvalidJson(problem.Path);
        }

        CloudEventDocument? document;
        try
        {
            document = JsonSerializer.Deserialize(json.Span, MessagingJsonContext.Default.CloudEventDocument);
        }
        catch (JsonException exception)
        {
            // 语法已经查过，到这里的是形状不对：顶层不是对象，或规范属性不是字符串。只留路径：异常消息带目标类型的全名
            return InvalidJson(exception.Path ?? RootPath);
        }

        // 顶层是 JSON 的 null，或不是 1.0 版：不认识的版本不猜着读
        if (document is null || document.SpecVersion != MessageEnvelope.SpecVersion)
        {
            return Error.Validation(MessagingErrors.InvalidEnvelope, MessagingMessages.EnvelopeSpecVersion, MessageArguments.Of(("specVersion", MessageEnvelope.SpecVersion)));
        }

        // id、source、type 是必填属性，缺一个或只有空白就不是合法的信封
        if (string.IsNullOrWhiteSpace(document.Id) || string.IsNullOrWhiteSpace(document.Source) || string.IsNullOrWhiteSpace(document.Type))
        {
            return Error.Validation(MessagingErrors.InvalidEnvelope, MessagingMessages.EnvelopeAttributesRequired);
        }

        DateTimeOffset? time = null;
        if (document.Time is not null)
        {
            // 只认 RFC 3339 的一条文法（与截止时间的文本同一条），不交给通用的日期解析：它照收空格代替 T、只有日期等写法，没有偏移的还按本机时区读
            if (!TimestampText.TryParse(document.Time, out var parsedTime))
            {
                return Error.Validation(MessagingErrors.InvalidEnvelope, MessagingMessages.EnvelopeInvalidTime, MessageArguments.Of(("time", document.Time)));
            }

            time = parsedTime;
        }

        // data 与 data_base64 互斥（CloudEvents 的 JSON 格式）：两个都带着数据时不挑一个读
        if (document.Data is not null && document.DataBase64 is not null)
        {
            return Error.Validation(MessagingErrors.InvalidEnvelope, MessagingMessages.EnvelopeDataConflict);
        }

        ReadOnlyMemory<byte> data = default;
        // 内联的 JSON 数据：照原文取字节，数字与转义的写法保持不变
        if (document.Data is { } element)
        {
            data = Encoding.UTF8.GetBytes(element.GetRawText());
        }
        else if (document.DataBase64 is not null)
        {
            // 二进制数据：从 Base64 还原；两个成员都没有时数据为空
            try
            {
                data = Convert.FromBase64String(document.DataBase64);
            }
            catch (FormatException)
            {
                // 不是合法的 Base64：整个信封不合法
                return Error.Validation(MessagingErrors.InvalidEnvelope, MessagingMessages.EnvelopeInvalidBase64);
            }
        }

        // 剩下的顶层成员都是扩展属性，逐个核对名字与值
        var extensions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in document.Extensions ?? [])
        {
            // 名字不合文法或撞上保留名：整个信封不合法，不悄悄丢掉这一个
            if (!EnvelopeExtensions.IsValidName(name))
            {
                return Error.Validation(MessagingErrors.InvalidEnvelope, MessagingMessages.EnvelopeInvalidExtension, MessageArguments.Of(("name", name)));
            }

            // 扩展值是字符串、数字或布尔：数字与布尔保留 JSON 原文（1.50 仍是 1.50）；null 视为没有这个属性；对象与数组装不进一个字符串值，整个信封不合法
            switch (value.ValueKind)
            {
                case JsonValueKind.String:
                    extensions[name] = value.GetString() ?? string.Empty;
                    break;
                case JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False:
                    extensions[name] = value.GetRawText();
                    break;
                case JsonValueKind.Null:
                    break;
                default:
                    return Error.Validation(MessagingErrors.InvalidEnvelope, MessagingMessages.EnvelopeInvalidExtensionValue, MessageArguments.Of(("name", name)));
            }
        }

        // 信封构造器会再次校验必填项与扩展名，把它的异常转为验证错误而不是抛出
        try
        {
            return Result.Success(new MessageEnvelope
            {
                Id = document.Id,
                Source = document.Source,
                Type = document.Type,
                Time = time,
                Subject = document.Subject,
                // 空串与只有空白的 dataschema 由信封的 init 拒绝，与 datacontenttype 为空同一条路（ADR-0305）
                DataSchema = document.DataSchema,
                // 数据在 data_base64 里而文档没写内容类型：不是 JSON，按二进制读；读成缺省的 application/json 会得到一个写不回去的信封
                DataContentType = document.DataContentType ?? (document.DataBase64 is not null ? BinaryDataContentType : DefaultDataContentType),
                Data = data,
                Extensions = extensions,
            });
        }
        catch (ArgumentException exception)
        {
            // 构造器的校验没过（如 dataschema 是空串）：原因放进验证错误返回
            return Error.Validation(MessagingErrors.InvalidEnvelope, MessagingMessages.EnvelopeInvalid, MessageArguments.Of(("reason", exception.Message)));
        }
    }

    /// <summary>
    /// 文档不是合法的 CloudEvents JSON
    /// </summary>
    /// <param name="path">出错的位置：语法错误与顶层不是对象为 <c>$</c>，重复的成员或类型不对的属性为它的路径</param>
    /// <returns>验证错误，原因里写出错的位置</returns>
    private static Error InvalidJson(string path)
        => Error.Validation(MessagingErrors.InvalidEnvelope, MessagingMessages.EnvelopeInvalidJson, MessageArguments.Of(("reason", path)));
}
