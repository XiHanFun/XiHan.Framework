// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.RegularExpressions;
using XiHan.Framework.Architecture.Tests.Model;

namespace XiHan.Framework.Architecture.Tests;

/// <summary>
/// 规范的一致性档表与规范文件、术语表、RFC 状态行一致
/// </summary>
/// <remarks>
/// 规则见 RFC-0024「一致性档」（ADR-0243）。向量是否都被回放由 <see cref="SpecVectorCoverageTests"/> 核对。这些检查原来在规范仓库的 <c>tools/speccheck</c> 与一致性模块（ADR-0404）
/// </remarks>
public sealed partial class SpecProfileTests
{
    /// <summary>
    /// 不按子系统划分的档
    /// </summary>
    /// <remarks>
    /// 其余的档要么是子系统（术语表的能力 ID 前缀），要么是 <c>provider:&lt;操作集&gt;</c>
    /// </remarks>
    private static readonly string[] _roles = ["core", "plugin", "host", "wasm"];

    /// <summary>
    /// 放规范性文件的目录
    /// </summary>
    private static readonly string[] _normative = ["rfcs", "conventions", "manifest", "plugin", "protocol", "provider", "packaging", "migration"];

    [Fact]
    public void ProfileTable_IsWellFormed()
    {
        var failures = new List<string>();
        foreach (var profile in ConformanceProfile.All)
        {
            if (!ProfileId().IsMatch(profile.Id))
            {
                failures.Add($"Profile id '{profile.Id}' does not follow the grammar.");
            }

            if (profile.Stability is not ("stable" or "experimental"))
            {
                failures.Add($"Profile '{profile.Id}' has the stability '{profile.Stability}'; it must be 'stable' or 'experimental'.");
            }

            if (profile.Title.Length == 0 || profile.Documents.Count == 0)
            {
                failures.Add($"Profile '{profile.Id}' must have a title and at least one document.");
            }

            // 黑盒核对目前只有插件协议一种
            failures.AddRange(profile.Runner.Where(static r => r != "plugin").Select(r => $"Profile '{profile.Id}' requires the black-box check '{r}', which does not exist."));
        }

        failures.AddRange(ConformanceProfile.All.GroupBy(static p => p.Id, StringComparer.Ordinal).Where(static g => g.Count() > 1).Select(static g => $"Profile '{g.Key}' is defined {g.Count()} times."));
        // core 是所有实现都要认领的档
        Assert.Contains(ConformanceProfile.All, static p => p.Id == "core");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void EveryNormativeDocument_BelongsToAProfile()
    {
        var listed = ConformanceProfile.All.SelectMany(static p => p.Documents).ToHashSet(StringComparer.Ordinal);
        var documents = _normative.SelectMany(static directory => SpecDocuments.Files(directory, ".md", ".json", ".proto")).ToList();
        Assert.True(documents.Count >= 40, $"Only {documents.Count} normative documents were found under '{Workspace.SpecRoot}'; is the spec submodule checked out?");

        var orphans = documents.Where(document => !listed.Contains(document)).ToList();
        var missing = listed.Where(static document => !File.Exists(SpecDocuments.PathOf(document))).Order(StringComparer.Ordinal).ToList();

        Assert.True(orphans.Count == 0, "Normative documents that belong to no profile: " + string.Join(", ", orphans));
        Assert.True(missing.Count == 0, "Documents that a profile lists but that do not exist: " + string.Join(", ", missing));
    }

    [Fact]
    public void EveryVector_BelongsToAProfile()
    {
        const string root = "conformance/vectors/";
        var listed = ConformanceProfile.All.SelectMany(static p => p.Vectors).ToHashSet(StringComparer.Ordinal);
        var vectors = SpecDocuments.Files("conformance/vectors", ".json").Select(static file => file[root.Length..]).ToHashSet(StringComparer.Ordinal);
        Assert.True(vectors.Count >= 20, $"Only {vectors.Count} vector files were found under '{Workspace.SpecRoot}'; is the spec submodule checked out?");

        var orphans = vectors.Except(listed, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var missing = listed.Except(vectors, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

        // SDK 的向量覆盖测试有按文件名认回放的：两个目录里有同名文件就分不出回放的是哪一个
        var ambiguous = vectors.GroupBy(static file => Path.GetFileName(file), StringComparer.Ordinal).Where(static g => g.Count() > 1).Select(static g => string.Join(" and ", g.Order(StringComparer.Ordinal))).ToList();

        Assert.True(orphans.Count == 0, "Vector files that belong to no profile: " + string.Join(", ", orphans));
        Assert.True(missing.Count == 0, "Vector files that a profile requires but that do not exist: " + string.Join(", ", missing));
        Assert.True(ambiguous.Count == 0, "Vector file names must be unique across directories: " + string.Join(", ", ambiguous));
    }

    [Fact]
    public void ProfileIds_ComeFromTheVocabulary()
    {
        var prefixes = Vocabulary.Entries.Select(static e => e.CapabilityPrefix).ToHashSet(StringComparer.Ordinal);
        var failures = new List<string>();
        foreach (var profile in ConformanceProfile.All.Where(static p => !_roles.Contains(p.Id, StringComparer.Ordinal)))
        {
            if (ProviderProfile().Match(profile.Id) is not { Success: true } match)
            {
                // 子系统档的档名就是能力 ID 前缀
                if (!prefixes.Contains(profile.Id))
                {
                    failures.Add($"Subsystem profile '{profile.Id}' is not a capability prefix of the vocabulary.");
                }

                continue;
            }

            // 操作集 caching.distributed@1 的规范文件是 provider/caching-distributed.md
            var set = match.Groups["set"].Value;
            var document = $"provider/{set.Replace('.', '-')}.md";
            if (!profile.Documents.Contains(document, StringComparer.Ordinal))
            {
                failures.Add($"Profile '{profile.Id}' must list its operation set document '{document}'.");
            }

            if (!prefixes.Contains(set.Split('.')[0]))
            {
                failures.Add($"Profile '{profile.Id}' names an operation set whose domain is not a capability prefix of the vocabulary.");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void RfcStatusLines_NameTheirProfiles()
    {
        var failures = new List<string>();
        foreach (var document in SpecDocuments.Files("rfcs", ".md"))
        {
            var status = File.ReadLines(SpecDocuments.PathOf(document)).FirstOrDefault(static line => line.StartsWith("> 状态：", StringComparison.Ordinal)) ?? string.Empty;
            if (StatusProfiles().Match(status) is not { Success: true } match)
            {
                failures.Add($"{document}: the status line must name its profiles as 一致性档：`…`.");
                continue;
            }

            // 状态行按档表里档的次序写，比较时不看次序
            var named = match.Groups["profile"].Captures.Select(static c => c.Value).Order(StringComparer.Ordinal).ToList();
            var expected = ConformanceProfile.All.Where(p => p.Documents.Contains(document, StringComparer.Ordinal)).Select(static p => p.Id).Order(StringComparer.Ordinal).ToList();
            if (!named.SequenceEqual(expected, StringComparer.Ordinal))
            {
                failures.Add($"{document}: the status line names the profiles [{string.Join(", ", named)}], but profiles.json lists it under [{string.Join(", ", expected)}].");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>
    /// 档名的文法：小写词，或 <c>provider:</c> 加操作集 ID 与大版本
    /// </summary>
    [GeneratedRegex(@"^(?:[a-z][a-z0-9]*|provider:[a-z][a-z0-9]*\.[a-z][a-z0-9-]*@[1-9][0-9]*)\z")]
    private static partial Regex ProfileId();

    /// <summary>
    /// 远程 Provider 的档名，捕获操作集
    /// </summary>
    [GeneratedRegex(@"^provider:(?<set>[^@]+)(@.*)?\z")]
    private static partial Regex ProviderProfile();

    /// <summary>
    /// RFC 状态行里的一致性档标注，逐个捕获档名
    /// </summary>
    [GeneratedRegex("一致性档：(?:`(?<profile>[^`]+)`、?)+")]
    private static partial Regex StatusProfiles();
}
