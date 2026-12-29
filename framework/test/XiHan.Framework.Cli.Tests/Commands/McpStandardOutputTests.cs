// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using System.Text.Json;
using XiHan.Framework.Cli.Migration;
using XiHan.Framework.Cli.Tests.Integration;
using XiHan.Framework.Hosting.CommandLine;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Cli.Tests.Commands;

/// <summary>
/// <c>xihan mcp</c> 的进程 stdout 只有协议消息
/// </summary>
/// <remarks>
/// 与工具入口一样把进程的 stdout 与 stderr 交给命令，内嵌应用直接写控制台的内容也收得到。用例替换进程的标准输出与标准错误，归入不并行的集合
/// </remarks>
[Collection(nameof(ProcessConsoleGroup))]
public sealed class McpStandardOutputTests
{
    [Fact]
    public async Task Mcp_WritesOnlyProtocolMessagesToStandardOutput_AndNoBanner()
    {
        using var project = new ProjectFixture(FrameworkInfo.Version);
        var initialize = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}""";
        var originalOutput = Console.Out;
        var originalError = Console.Error;
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit;
        // 在执行命令之前替换：内嵌应用的 Banner 在宿主启动时取进程的控制台
        Console.SetOut(output);
        Console.SetError(error);
        try
        {
            exit = await CliHost.RunAsync(["mcp", "--locale", "en-US", "--path", project.Root], Console.Out, Console.Error, new RecordingLauncher(), MigrationRuleSets.All, new MemoryStream(Encoding.UTF8.GetBytes(initialize)), TestContext.Current.CancellationToken);
        }
        finally
        {
            Console.SetOut(originalOutput);
            Console.SetError(originalError);
        }

        Assert.Equal(CommandLineExitCodes.Success, exit);
        // stdout 每一行都必须是 JSON-RPC 消息：混进 Banner 即多出几行、解析失败
        var line = Assert.Single(output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries));
        using var reply = JsonDocument.Parse(line.TrimEnd('\r'));
        Assert.Equal("2.0", reply.RootElement.GetProperty("jsonrpc").GetString());
        Assert.Equal(1, reply.RootElement.GetProperty("id").GetInt32());
        // 版本一致时没有提示，Banner 也不改写 stderr：MCP 客户端把 stderr 当日志收集
        Assert.Equal(string.Empty, error.ToString());
    }
}
