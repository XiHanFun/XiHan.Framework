// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using XiHan.Framework.Hosting.CommandLine;
using XiHan.Framework.Plugins.Conformance;
using XiHan.Framework.Plugins.Conformance.Verification;

namespace XiHan.Framework.Cli.Tests.Plugins;

/// <summary>
/// <c>xihan plugin verify</c> 端到端：以示例插件 EchoPlugin 与改坏的副本核对
/// </summary>
/// <remarks>
/// 与其他执行命令的测试同一集合：执行命令会设置进程级的默认消息作用域
/// </remarks>
[Collection("Cli")]
public sealed class PluginCommandTests
{
    /// <summary>
    /// 全部用例名，按执行顺序
    /// </summary>
    /// <remarks>
    /// 六个 SDK 的测试按这些名字断言，改名与调序都是对使用者的破坏
    /// </remarks>
    private static readonly string[] _caseNames =
    [
        "handshake", "refusal", "session", "lifecycle", "order", "unknown-operation", "declared-operations", "unavailable",
        "event", "event-envelope", "unsubscribed", "stream", "configuration", "stop-early", "stdin",
    ];

    /// <summary>
    /// 执行 <c>plugin</c> 命令，返回退出码与两路输出（按 LF 换行）
    /// </summary>
    private static async Task<(int Exit, string Output, string Error)> RunAsync(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var exit = await CliHost.RunAsync(["plugin", .. args, "--locale", "en-US"], output, error, new RecordingLauncher(), TestContext.Current.CancellationToken);
        return (exit, output.ToString().Replace("\r\n", "\n", StringComparison.Ordinal), error.ToString().Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    /// <summary>
    /// 读标准错误最后一行里的错误码
    /// </summary>
    private static string CodeOf(string error)
    {
        using var document = JsonDocument.Parse(error.TrimEnd('\n').Split('\n')[^1]);
        return document.RootElement.GetProperty("code").GetString()!;
    }

    [Fact]
    public void Cases_MatchTheConformanceSuite()
    {
        Assert.Equal(_caseNames, PluginVerificationCases.All.Select(static c => c.Name));
        // 套件与用例表各列一遍用例：只在一边加了用例时在这里发现
        var facts = typeof(PluginProtocolConformance).GetMethods().Count(static m => m.GetCustomAttribute<FactAttribute>() is not null);
        Assert.Equal(PluginVerificationCases.All.Count, facts);
    }

    [Fact]
    public async Task Verify_AConformingPlugin_PassesEveryCase()
    {
        // 需要宿主回调的两个操作要等到重试用完才失败，套件的测试已经覆盖，这里不调
        var (exit, output, error) = await RunAsync(
            "verify", "--dir", EchoPluginCopy.BuiltDirectory, "--sample", """echoes.create={"text":"hi"}""",
            "--exclude", "echoes.crash", "--exclude", "echoes.relay", "--exclude", "echoes.publish", "--envelopes", "events.list", "--json", "--quiet");

        var results = JsonNode.Parse(output)!.AsArray();
        Assert.All(results, static result => Assert.True((bool)result!["passed"]!, result.ToJsonString()));
        Assert.All(results, static result => Assert.False((bool)result!["skipped"]!, result.ToJsonString()));
        Assert.Equal(_caseNames, results.Select(static result => (string)result!["case"]!));
        // 通过的用例没有原因，成员只有这四个
        Assert.Equal(["case", "passed", "skipped", "durationMs"], results[0]!.AsObject().Select(static member => member.Key));
        Assert.Equal(CommandLineExitCodes.Success, exit);
        Assert.Empty(error);
    }

    [Fact]
    public async Task Verify_WithoutAnEnvelopeOperation_SkipsThatCase_AndStillSucceeds()
    {
        var (exit, output, error) = await RunAsync("verify", "--dir", EchoPluginCopy.BuiltDirectory, "--case", "event-envelope", "--case", "stop-early");

        var lines = output.Split('\n');
        Assert.Matches("^SKIP  event-envelope        No operation that echoes the delivered envelopes is given\\.$", lines[0]);
        Assert.Matches("^PASS  stop-early            \\d+ ms$", lines[1]);
        Assert.Equal("1 passed, 0 failed, 1 skipped.", lines[3]);
        Assert.Equal(CommandLineExitCodes.Success, exit);
        // 没有 --quiet：插件自己的输出转发到标准错误
        Assert.Contains("[plugins.xihan.samples.echo] ", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Verify_APluginThatContradictsItsManifest_FailsWithTheReason()
    {
        using var plugin = new EchoPluginCopy();
        // 清单少写一个操作：插件握手时声明了清单之外的操作
        plugin.EditManifest(static manifest => manifest["contributes"]!["operations"]!.AsArray().RemoveAt(0));

        var (exit, output, error) = await RunAsync("verify", "--dir", plugin.Directory, "--case", "handshake", "--case", "refusal", "--quiet");

        var lines = output.Split('\n');
        Assert.StartsWith("FAIL  handshake             The host would refuse the handshake with PLUGINS_VALIDATION_004: ", lines[0], StringComparison.Ordinal);
        Assert.Contains("echoes.create", lines[0], StringComparison.Ordinal);
        // 一个没过不影响后面的用例
        Assert.StartsWith("PASS  refusal ", lines[1], StringComparison.Ordinal);
        Assert.Equal("1 passed, 1 failed, 0 skipped.", lines[3]);
        // 没过的是插件，不是命令出错：退出码 1，标准错误没有失败 JSON
        Assert.Equal(CommandLineExitCodes.Unexpected, exit);
        Assert.Empty(error);
    }

    [Fact]
    public async Task Verify_APluginThatDoesNotStart_FailsEveryCase()
    {
        using var plugin = new EchoPluginCopy();
        // 只剩启动器，没有程序集：进程启动后立即退出
        plugin.Delete("EchoPlugin.dll");

        var (exit, output, _) = await RunAsync("verify", "--dir", plugin.Directory, "--case", "handshake", "--case", "stdin", "--json");

        var results = JsonNode.Parse(output)!.AsArray();
        Assert.Equal(2, results.Count);
        Assert.All(results, static result =>
        {
            Assert.False((bool)result!["passed"]!);
            Assert.StartsWith("The plugin did not start: PLUGINS_UNEXPECTED_002: ", (string)result["message"]!, StringComparison.Ordinal);
        });
        Assert.Equal(CommandLineExitCodes.Unexpected, exit);
    }

    [Fact]
    public async Task Verify_Cancelled_StopsThePlugin_AndReportsNoVerdict()
    {
        // 副本在用例结束时删除：插件进程还在的话 Windows 上删不掉
        using var plugin = new EchoPluginCopy();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var output = new StringWriter();
        var error = new CancellingWriter(cancellation);

        var exit = await CliHost.RunAsync(["plugin", "verify", "--dir", plugin.Directory], output, error, new RecordingLauncher(), cancellation.Token);

        Assert.Equal(CommandLineExitCodes.Cancelled, exit);
        Assert.DoesNotContain("FAIL", output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData]
    [InlineData("check")]
    [InlineData("Verify", "--dir", "echo")]
    [InlineData("verify")]
    [InlineData("verify", "--dir", "echo", "--case", "unknown")]
    public async Task InvalidUsage_ExitsWithTheUsageCode(params string[] args)
    {
        var (exit, output, error) = await RunAsync(args);

        Assert.Equal(CommandLineExitCodes.Usage, exit);
        Assert.Equal(CommandLineErrors.UsageInvalid, CodeOf(error));
        Assert.Empty(output);
    }

    [Fact]
    public async Task DirectoryWithoutAUsablePlugin_IsReportedBeforeAnyCase()
    {
        using var plugin = new EchoPluginCopy();

        // 没有清单
        var (missing, _, missingError) = await RunAsync("verify", "--dir", Path.Combine(plugin.Directory, "missing"));
        Assert.Equal((CommandLineExitCodes.Validation, "PLUGINS_VALIDATION_001"), (missing, CodeOf(missingError)));

        // 入口指向的文件不存在
        plugin.EditManifest(static manifest => manifest["entry"] = "nowhere");
        var (executable, output, executableError) = await RunAsync("verify", "--dir", plugin.Directory);
        Assert.Equal((CommandLineExitCodes.NotFound, "PLUGINS_NOTFOUND_001"), (executable, CodeOf(executableError)));
        Assert.Empty(output);

        // 不是进程外插件
        plugin.EditManifest(static manifest => manifest["isolation"] = "wasm");
        var (isolation, _, isolationError) = await RunAsync("verify", "--dir", plugin.Directory);
        Assert.Equal((CommandLineExitCodes.Validation, "PLUGINS_VALIDATION_001"), (isolation, CodeOf(isolationError)));
        // 插件协议的文案也已译出，不是消息键
        Assert.Contains("does not describe an out-of-process plugin", isolationError, StringComparison.Ordinal);
    }
}
