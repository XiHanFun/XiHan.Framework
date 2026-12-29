// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;

namespace XiHan.Framework.Architecture.Tests.Model;

/// <summary>
/// 规范的一个一致性档（<c>spec/conformance/profiles.json</c>，RFC-0024）
/// </summary>
/// <param name="Id">档名</param>
/// <param name="Title">给人看的名字</param>
/// <param name="Stability">成熟度：<c>stable</c> 或 <c>experimental</c></param>
/// <param name="Documents">属于这个档的规范文件，路径相对规范根目录</param>
/// <param name="Vectors">这个档要求回放的向量，路径相对 <c>conformance/vectors</c></param>
/// <param name="Runner">这个档要求通过的黑盒核对，没有为空</param>
internal sealed record ConformanceProfile(string Id, string Title, string Stability, IReadOnlyList<string> Documents, IReadOnlyList<string> Vectors, IReadOnlyList<string> Runner)
{
    /// <summary>
    /// 全部档，按档表的顺序
    /// </summary>
    public static IReadOnlyList<ConformanceProfile> All { get; } = Load();

    /// <summary>
    /// 读取档表
    /// </summary>
    /// <returns>全部档</returns>
    private static List<ConformanceProfile> Load()
    {
        using var table = JsonDocument.Parse(File.ReadAllText(SpecDocuments.PathOf("conformance/profiles.json")));
        return
        [
            .. table.RootElement.GetProperty("profiles").EnumerateArray().Select(static p => new ConformanceProfile(
                p.GetProperty("id").GetString()!,
                p.GetProperty("title").GetString()!,
                p.GetProperty("stability").GetString()!,
                Texts(p, "documents"),
                Texts(p, "vectors"),
                Texts(p, "runner"))),
        ];
    }

    /// <summary>
    /// 读出一个可以省略的字符串数组成员
    /// </summary>
    /// <param name="profile">档的 JSON 对象</param>
    /// <param name="name">成员名</param>
    /// <returns>数组的各项；没写这个成员为空</returns>
    private static IReadOnlyList<string> Texts(JsonElement profile, string name) => profile.TryGetProperty(name, out var values) ? [.. values.EnumerateArray().Select(static v => v.GetString()!)] : [];
}
