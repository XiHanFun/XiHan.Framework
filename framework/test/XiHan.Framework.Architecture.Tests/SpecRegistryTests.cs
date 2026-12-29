// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.RegularExpressions;
using XiHan.Framework.Architecture.Tests.Model;

namespace XiHan.Framework.Architecture.Tests;

/// <summary>
/// 规范的错误码与能力 ID 登记表自洽，正文与向量里用到的框架错误码都已登记
/// </summary>
/// <remarks>
/// 规则见 <c>conventions/error-codes.md</c>（ADR-0242）与 <c>conventions/capability-ids.md</c>（ADR-0276）。这些检查原来在规范仓库的 <c>tools/speccheck</c>（ADR-0404）
/// </remarks>
public sealed partial class SpecRegistryTests
{
    [Fact]
    public void ErrorCodes_AreRegisteredOnce_AndNeverReused()
    {
        var codes = ErrorCodeRegistry.Registered;
        Assert.True(codes.Count >= 100, $"Only {codes.Count} error codes were found, which suggests the table failed to parse: '{ErrorCodeRegistry.Document}'.");

        var failures = new List<string>();
        foreach (var (part, name) in new[] { (codes, "registered"), (ErrorCodeRegistry.Retired, "retired") })
        {
            // 域内序号唯一：同一个错误码登记两次，意味着它对应两种不同的失败
            failures.AddRange(part.GroupBy(static code => code, StringComparer.Ordinal).Where(static g => g.Count() > 1).Select(g => $"'{g.Key}' is {name} {g.Count()} times."));
            failures.AddRange(part.Where(static code => !ErrorCodeRegistry.Domains.Contains(ErrorCodeRegistry.DomainOf(code))).Select(code => $"'{code}' is {name}, but its domain is not an error code domain of the vocabulary."));
        }

        // 撤销的序号不复用：同一个码不能既撤销又登记
        failures.AddRange(ErrorCodeRegistry.Retired.Intersect(codes, StringComparer.Ordinal).Select(static code => $"'{code}' is both registered and retired."));

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void ErrorCodes_InTheSpecAreRegisteredOrRetired()
    {
        var known = ErrorCodeRegistry.Registered.Concat(ErrorCodeRegistry.Retired).ToHashSet(StringComparer.Ordinal);
        var files = SpecDocuments.Files("", ".md", ".json", ".proto").Where(static file => file != ErrorCodeRegistry.Document).ToList();
        Assert.True(files.Count >= 50, $"Only {files.Count} files were found under '{Workspace.SpecRoot}'; is the spec submodule checked out?");

        // 域不在术语表里的是应用自定义的码（示例里的 ORDERS 等），不归登记表管
        var failures = files
            .SelectMany(static file => File.ReadLines(SpecDocuments.PathOf(file)).SelectMany((line, index) => ErrorCode().Matches(line).Select(m => (Place: $"{file}:{index + 1}", Code: m.Value))))
            .Where(use => ErrorCodeRegistry.Domains.Contains(ErrorCodeRegistry.DomainOf(use.Code)) && !known.Contains(use.Code))
            .Select(static use => $"{use.Place}: {use.Code}")
            .ToList();

        Assert.True(failures.Count == 0, $"Framework error codes that '{ErrorCodeRegistry.Document}' neither registers nor retires:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [Fact]
    public void Capabilities_AreRegisteredOnce_AndReservedOnesAreListed()
    {
        var registered = CapabilityRegistry.Registered;
        Assert.True(registered.Count >= 40, $"Only {registered.Count} capability IDs were found, which suggests the table failed to parse: '{CapabilityRegistry.Document}'.");

        var prefixes = Vocabulary.Entries.Select(static e => e.CapabilityPrefix).ToHashSet(StringComparer.Ordinal);
        var failures = registered.GroupBy(static id => id, StringComparer.Ordinal).Where(static g => g.Count() > 1).Select(static g => $"Capability '{g.Key}' is registered {g.Count()} times.").ToList();
        foreach (var id in registered)
        {
            var match = CapabilityId().Match(id);
            // 不合文法的 ID 写不进清单，只能作为保留项留着：ID 一经登记不删
            if (!match.Success && !CapabilityRegistry.Marked.Contains(id, StringComparer.Ordinal))
            {
                failures.Add($"Capability '{id}' does not follow the grammar '<domain>.<capability>'; only a reserved ID may be malformed.");
            }

            if (match.Success && !prefixes.Contains(match.Groups["domain"].Value))
            {
                failures.Add($"Capability '{id}' uses a domain that is not a capability prefix of the vocabulary.");
            }
        }

        // 表里的标注与「保留」一节一一对应：只改了一处时在这里失败
        var marked = CapabilityRegistry.Marked.Order(StringComparer.Ordinal).ToList();
        var reserved = CapabilityRegistry.Reserved.Order(StringComparer.Ordinal).ToList();
        if (!marked.SequenceEqual(reserved, StringComparer.Ordinal))
        {
            failures.Add($"The registry marks [{string.Join(", ", marked)}] as reserved, but the reserved section lists [{string.Join(", ", reserved)}].");
        }

        // 全部实现之后，把那一节与这条检查一起去掉
        if (reserved.Count == 0)
        {
            failures.Add("The reserved section lists no capability; drop the section and this check together when every capability is implemented.");
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>
    /// 文本里的错误码
    /// </summary>
    [GeneratedRegex(@"\b[A-Z]+_[A-Z]+_[0-9]{3}\b")]
    private static partial Regex ErrorCode();

    /// <summary>
    /// 能力 ID 的文法，捕获领域
    /// </summary>
    [GeneratedRegex(@"^(?<domain>[a-z][a-z0-9]*)\.[a-z][a-z0-9-]*\z")]
    private static partial Regex CapabilityId();
}
