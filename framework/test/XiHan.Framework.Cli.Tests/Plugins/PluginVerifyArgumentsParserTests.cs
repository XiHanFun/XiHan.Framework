// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Cli.Plugins;
using XiHan.Framework.Hosting.CommandLine;
using XiHan.Framework.Hosting.CommandLine.Parsing;
using XiHan.Framework.Plugins.Conformance.Verification;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Cli.Tests.Plugins;

/// <summary>
/// <c>plugin verify</c> 的选项换成核对的输入
/// </summary>
public sealed class PluginVerifyArgumentsParserTests
{
    /// <summary>
    /// 解析 <c>plugin verify</c> 后面的记号
    /// </summary>
    private static Result<PluginVerifyArguments> Parse(params string[] args) => PluginVerifyArgumentsParser.Parse(CommandLineParser.Parse(["plugin", "verify", .. args]));

    [Fact]
    public void OnlyTheDirectory_UsesTheDefaults_AndEveryCase()
    {
        var arguments = Parse("--dir", "echo").ValueOrThrow();

        Assert.Equal(Path.GetFullPath("echo"), arguments.Options.PluginDirectory);
        Assert.Equal(TimeSpan.FromSeconds(15), arguments.Options.Timeout);
        Assert.Equal("{}", arguments.Options.ConfigurationJson);
        Assert.Empty(arguments.Options.SampleRequests);
        Assert.Empty(arguments.Options.ExcludedOperations);
        Assert.Null(arguments.Options.EnvelopeOperation);
        Assert.True(arguments.Options.VerifiesSessionToken);
        Assert.Same(PluginVerificationCases.All, arguments.Cases);
    }

    [Fact]
    public void EveryOption_IsCarriedOver()
    {
        var arguments = Parse(
            "--dir", "echo", "--timeout", "0.5", "--config", """{"greeting":"hi"}""",
            "--sample", """a.get={"id":"x=y"}""", "--sample", "a.list=[]", "--sample", """a.get={"id":"last"}""",
            "--exclude", "a.crash", "--exclude", "a.relay", "--envelopes", "events.list").ValueOrThrow();

        Assert.Equal(TimeSpan.FromMilliseconds(500), arguments.Options.Timeout);
        Assert.Equal("""{"greeting":"hi"}""", arguments.Options.ConfigurationJson);
        // 同一个操作给了两次时以最后一次为准；样例的根不必是对象
        Assert.Equal(new Dictionary<string, string> { ["a.get"] = """{"id":"last"}""", ["a.list"] = "[]" }, arguments.Options.SampleRequests);
        Assert.Equal(["a.crash", "a.relay"], arguments.Options.ExcludedOperations.Order(StringComparer.Ordinal));
        Assert.Equal("events.list", arguments.Options.EnvelopeOperation);
    }

    [Fact]
    public void Sample_IsSplitAtTheFirstEqualsSign()
    {
        var arguments = Parse("--dir", "echo", "--sample", """a.get={"id":"x=y"}""").ValueOrThrow();

        Assert.Equal("""{"id":"x=y"}""", arguments.Options.SampleRequests["a.get"]);
    }

    [Fact]
    public void Cases_RunOnceEach_InTheTableOrder()
    {
        var arguments = Parse("--dir", "echo", "--case", "stdin", "--case", "handshake", "--case", "stdin").ValueOrThrow();

        Assert.Equal(["handshake", "stdin"], arguments.Cases.Select(static c => c.Name));
    }

    [Theory]
    [InlineData(CliMessages.PluginDirRequired)]
    [InlineData(CliMessages.PluginDirRequired, "--dir=")]
    [InlineData(CliMessages.PluginTimeoutInvalid, "--dir", "echo", "--timeout", "15s")]
    [InlineData(CliMessages.PluginTimeoutInvalid, "--dir", "echo", "--timeout", "0")]
    [InlineData(CliMessages.PluginTimeoutInvalid, "--dir", "echo", "--timeout", "NaN")]
    [InlineData(CliMessages.PluginTimeoutInvalid, "--dir", "echo", "--timeout", "3601")]
    [InlineData(CliMessages.PluginConfigInvalid, "--dir", "echo", "--config", "[]")]
    [InlineData(CliMessages.PluginConfigInvalid, "--dir", "echo", "--config", "{")]
    [InlineData(CliMessages.PluginSampleInvalid, "--dir", "echo", "--sample", "a.get")]
    [InlineData(CliMessages.PluginSampleInvalid, "--dir", "echo", "--sample", "={}")]
    [InlineData(CliMessages.PluginSampleJsonInvalid, "--dir", "echo", "--sample", "a.get=")]
    [InlineData(CliMessages.PluginCaseUnknown, "--dir", "echo", "--case", "Handshake")]
    public void InvalidOptions_AreUsageErrors(string key, params string[] args)
    {
        var error = Parse(args).Error;

        Assert.NotNull(error);
        Assert.Equal(CommandLineErrors.UsageInvalid, error.Code);
        Assert.Equal(key, error.MessageKey);
    }

    [Fact]
    public void SampleWithALoneSurrogate_IsAUsageError_AndIsNotRepaired()
    {
        // 特性参数存不下孤立的代理项，所以不放进上面的数据里
        var error = Parse("--dir", "echo", "--sample", "a.get=\"\uD800\"").Error;

        Assert.Equal(CliMessages.PluginSampleJsonInvalid, error?.MessageKey);
    }
}
