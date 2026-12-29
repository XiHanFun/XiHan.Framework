// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ModelContextProtocol.Protocol;

namespace XiHan.Framework.AI.Mcp;

/// <summary>
/// 处理对方返回的文字
/// </summary>
internal static class McpText
{
    /// <summary>
    /// 结构化内容的写法：只转义 JSON 必须转义的字符
    /// </summary>
    /// <remarks>
    /// 不输出到网页；中文等照原样写，模型看得懂也省令牌，密钥也不会因为转义而认不出来
    /// </remarks>
    private static readonly JsonWriterOptions _plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// 取一次调用返回的文字
    /// </summary>
    /// <remarks>
    /// 图片、音频等不取；没有文字时取结构化内容的 JSON
    /// </remarks>
    /// <param name="result">对方的返回</param>
    /// <returns>多段以换行相接的文字；两样都没有时为空串</returns>
    public static string Of(CallToolResult result)
    {
        var text = new StringBuilder();
        foreach (var block in result.Content)
        {
            var part = block switch
            {
                TextContentBlock content => content.Text,
                EmbeddedResourceBlock { Resource: TextResourceContents resource } => resource.Text,
                ResourceLinkBlock link => $"{link.Name}: {link.Uri}",
                _ => null,
            };
            if (!string.IsNullOrEmpty(part))
            {
                text.Append(text.Length > 0 ? "\n" : string.Empty).Append(part);
            }
        }

        return text.Length == 0 && result.StructuredContent is { } structured ? Json(structured) : text.ToString();
    }

    /// <summary>
    /// 截到最多这么多个字符
    /// </summary>
    /// <param name="text">文字</param>
    /// <param name="limit">上限，UTF-16 码元</param>
    /// <returns>不超过上限的文字，不会把一个字符切成两半</returns>
    public static string Clip(string text, int limit)
    {
        if (text.Length <= limit)
        {
            return text;
        }

        // 正好切在代理对中间时少取一个，留下半个写进 JSON 会变成乱码
        return text[..(char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit)];
    }

    /// <summary>
    /// 把 JSON 元素写成文字
    /// </summary>
    /// <param name="element">JSON 元素</param>
    /// <returns>JSON 文本</returns>
    private static string Json(JsonElement element)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, _plain))
        {
            element.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
