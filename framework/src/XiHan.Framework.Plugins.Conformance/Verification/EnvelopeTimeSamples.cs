// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using XiHan.Framework.Kernel.Json;

namespace XiHan.Framework.Plugins.Conformance.Verification;

/// <summary>
/// 一致性用例投递的信封 <c>time</c> 文本
/// </summary>
/// <remarks>
/// 取自随包内嵌的规范向量 <c>plugin/envelope-times.json</c> 与 <c>plugin/sdk-envelope-times.json</c>（<c>invocation.md</c> §7，ADR-0327），不在这里另抄一份：
/// 插件必须读不出的是前者的 <c>invalid</c> 与后者 <c>unreadable</c> 的 <c>text</c>，宿主的写法是前者 <c>written</c> 里第一个有时刻的 <c>text</c>
/// </remarks>
internal static class EnvelopeTimeSamples
{
    /// <summary>
    /// 内嵌向量的逻辑名前缀
    /// </summary>
    private const string ResourcePrefix = "Vectors/plugin/";

    /// <summary>
    /// 插件必须读不出、以 gRPC <c>InvalidArgument</c> 拒绝那次投递的文本
    /// </summary>
    private static readonly Lazy<IReadOnlyList<string>> _unreadable = new(LoadUnreadable);

    /// <summary>
    /// 宿主写给插件的一个文本
    /// </summary>
    private static readonly Lazy<string> _hostWritten = new(LoadHostWritten);

    /// <summary>
    /// 插件必须读不出的文本
    /// </summary>
    /// <remarks>
    /// 按向量里的先后：先 <c>envelope-times.json</c> 的 <c>invalid</c>，再 <c>sdk-envelope-times.json</c> 的 <c>unreadable</c>
    /// </remarks>
    public static IReadOnlyList<string> Unreadable => _unreadable.Value;

    /// <summary>
    /// 宿主的写法
    /// </summary>
    /// <remarks>
    /// 换算成 UTC、七位小数、<c>+00:00</c>（<c>invocation.md</c> §4「宿主写给插件的」）
    /// </remarks>
    public static string HostWritten => _hostWritten.Value;

    /// <summary>
    /// 读两份向量里必须读不出的文本
    /// </summary>
    /// <returns>两份向量依次拼接的文本</returns>
    private static IReadOnlyList<string> LoadUnreadable()
    {
        using var host = Load("envelope-times.json");
        using var sdk = Load("sdk-envelope-times.json");
        // 两份依次取全部文本，缺文本说明向量不是预期的形态
        return
        [
            .. host.RootElement.GetProperty("invalid").EnumerateArray().Select(static text => text.GetString() ?? throw Malformed("envelope-times.json")),
            .. sdk.RootElement.GetProperty("unreadable").EnumerateArray().Select(static item => item.GetProperty("text").GetString() ?? throw Malformed("sdk-envelope-times.json")),
        ];
    }

    /// <summary>
    /// 读 <c>written</c> 里第一个有时刻的文本
    /// </summary>
    /// <returns>宿主写出的时间文本</returns>
    private static string LoadHostWritten()
    {
        using var host = Load("envelope-times.json");
        // 从前往后找第一个有时刻的
        foreach (var written in host.RootElement.GetProperty("written").EnumerateArray())
        {
            // 时刻为 null 是没有时间的信封，跳过
            if (written.GetProperty("instant").ValueKind != JsonValueKind.Null)
            {
                return written.GetProperty("text").GetString() ?? throw Malformed("envelope-times.json");
            }
        }

        // 一个有时刻的都没有：向量不是预期的形态
        throw Malformed("envelope-times.json");
    }

    /// <summary>
    /// 读一份内嵌的向量
    /// </summary>
    /// <remarks>
    /// 先过 JSON 文本的共同检查（重复成员、嵌套层数），与测试里严格读取向量的口径相同
    /// </remarks>
    /// <param name="name">向量的文件名，不带目录</param>
    /// <returns>解析好的文档，由调用方释放</returns>
    private static JsonDocument Load(string name)
    {
        using var stream = typeof(EnvelopeTimeSamples).Assembly.GetManifestResourceStream(ResourcePrefix + name)
            ?? throw new InvalidOperationException($"The spec vector 'plugin/{name}' is not embedded in the conformance suite.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var text = buffer.ToArray();
        return JsonText.FindProblem(text).HasValue
            ? throw Malformed(name)
            : JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = JsonText.MaxDepth, AllowDuplicateProperties = false });
    }

    /// <summary>
    /// 内嵌的向量不是预期形态时的异常
    /// </summary>
    /// <param name="name">向量的文件名，不带目录</param>
    /// <returns>说明是哪份向量的异常</returns>
    private static InvalidOperationException Malformed(string name) => new($"The embedded spec vector 'plugin/{name}' does not have the expected shape.");
}
