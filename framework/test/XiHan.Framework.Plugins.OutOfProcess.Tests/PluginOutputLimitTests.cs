// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using XiHan.Framework.Plugins.OutOfProcess.Processes;
using XiHan.Framework.Plugins.OutOfProcess.Tests.Fixtures;
using XiHan.Framework.Plugins.Protocol;
using XiHan.Framework.Plugins.Protocol.Handshake;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Plugins.OutOfProcess.Tests;

/// <summary>
/// 插件 stdout / stderr 的单行长度上限（ADR-0185）与读不出的日志行
/// </summary>
/// <remarks>
/// 插件不可信：宿主逐行读它的输出，一行不带换行符写上几十 MB，宿主就得把它整行装进内存；一行写坏了也不能让后面的输出都读不到。用脚本作插件（Windows 上 <c>.cmd</c> 经 <c>type</c> 原样输出文件，Unix 上 <c>/bin/sh</c> 经 <c>cat</c>），输出预先写好的内容
/// </remarks>
public sealed class PluginOutputLimitTests : IAsyncDisposable
{
    /// <summary>
    /// 超长行的字符数
    /// </summary>
    private const int Huge = 8 * 1024 * 1024;

    /// <summary>
    /// 删临时目录时最多等几次
    /// </summary>
    private const int DeleteAttempts = 50;

    /// <summary>
    /// 脚本与输出文件所在的临时目录
    /// </summary>
    /// <remarks>
    /// 每个用例一个，也是脚本插件的工作目录
    /// </remarks>
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("xihan-flood-");

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        // 这个目录是脚本插件（cmd.exe 或 sh）的工作目录，脚本还读着里面的输出文件。宿主只等到根进程退出，进程树里别的进程（Windows 上的 conhost）的终止是异步的，
        // 全量测试负载高时它们放开目录与文件的句柄要晚一些，删除即以 IOException 失败；稍等再删，最多约 5 秒，仍删不掉照常抛出
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                _directory.Delete(recursive: true);
                return;
            }
            catch (IOException) when (attempt < DeleteAttempts)
            {
                await Task.Delay(100);
            }
            catch (IOException exception)
            {
                // 重试用尽：把此刻占着句柄的进程与还剩的条目写进失败信息，下次偶发能查根因（ADR-0338）；原来的异常放进 InnerException
                throw new IOException($"Could not delete '{_directory.FullName}' after {DeleteAttempts} attempts; {FileHolders.Describe(_directory.FullName)}.", exception);
            }
        }
    }

    [Fact]
    public async Task OverlongHandshakeLine_IsRejected_WithoutKeepingTheWholeLine()
    {
        var launched = await PluginProcess.LaunchAsync(Launch(new string('x', Huge)), new FakeTimeProvider(), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(PluginErrors.InvalidHandshake, launched.Error?.Code);
        // 修之前原因里带着整行（8 MiB）
        Assert.InRange(launched.Error!.Message.Length, 1, 64 * 1024);
    }

    [Fact]
    public async Task OverlongOutputLine_IsLoggedTruncated_AndTheNextLineStillArrives()
    {
        using var logs = new LogCapture();
        await RunUntilAfterAsync(new string('y', Huge), logs);

        var flooded = Assert.Single(logs.Entries, static e => e.Message.Contains("yyyy", StringComparison.Ordinal));
        Assert.InRange(flooded.Message.Length, PluginProcess.MaxOutputLineChars, PluginProcess.MaxOutputLineChars + 1024);
        Assert.Contains(logs.Entries, static e => e.Level == LogLevel.Warning && e.Message.Contains(PluginProcess.MaxOutputLineChars.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    [Fact]
    public async Task OutputLineWithALoneSurrogateEscape_IsLoggedAsText_AndTheNextLineStillArrives()
    {
        // 语法正确的 JSON，但 \ud800 没有配对的低位代理项，取文本时抛 InvalidOperationException；修之前输出泵当成管道关闭而结束
        const string broken = """{"level":"error","message":"\ud800"}""";
        using var logs = new LogCapture();
        await RunUntilAfterAsync(broken, logs);

        var entry = Assert.Single(logs.Entries, static e => e.Message.Contains("ud800", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Contains(broken, entry.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 启动一个握手后先输出 <paramref name="line"/>、再输出 <c>after</c> 的脚本插件，等到 <c>after</c> 进了日志
    /// </summary>
    private async Task RunUntilAfterAsync(string line, LogCapture logs)
    {
        using var factory = LoggerFactory.Create(builder => builder.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
        var endpoint = OperatingSystem.IsWindows()
            ? new PluginEndpoint(PluginEndpoint.NamedPipe, @"\\.\pipe\xihan-flood-plugin")
            : new PluginEndpoint(PluginEndpoint.Unix, Path.Combine(_directory.FullName, "plugin.sock"));
        var output = endpoint.ToHandshakeLine() + "\n" + line + "\nafter\n";

        var launched = (await PluginProcess.LaunchAsync(Launch(output), new FakeTimeProvider(), factory.CreateLogger("plugin"), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(60))).ValueOrThrow();
        await using (launched)
        {
            for (var attempt = 0; !logs.Entries.Any(static e => e.Message.Contains("after", StringComparison.Ordinal)); attempt++)
            {
                Assert.True(attempt < 600, "The line after the first one never arrived.");
                await Task.Delay(50);
            }
        }
    }

    /// <summary>
    /// 启动一个把 <paramref name="output"/> 原样写到 stdout 的脚本插件的参数
    /// </summary>
    /// <remarks>
    /// 写完输出后脚本等着 stdin 关闭才退出，与真实插件一样一直活到宿主释放它：写完就退出的话，宿主还没读到握手行、进程已经没了时按崩溃返回，用例随负载偶发失败。等待用 shell 内建的命令，不多起一个进程
    /// </remarks>
    /// <param name="output">要写到 stdout 的内容，含换行符</param>
    /// <returns>插件进程的启动参数，握手时限 30 秒</returns>
    private PluginLaunch Launch(string output)
    {
        var content = Path.Combine(_directory.FullName, "output.txt");
        File.WriteAllText(content, output, new UTF8Encoding(false));
        string script;
        if (OperatingSystem.IsWindows())
        {
            script = Path.Combine(_directory.FullName, "flood.cmd");
            File.WriteAllText(script, $"@type \"{content}\"\r\n@set /p line=\r\n");
        }
        else
        {
            script = Path.Combine(_directory.FullName, "flood.sh");
            File.WriteAllText(script, $"#!/bin/sh\ncat '{content}'\nread -r line\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var host = OperatingSystem.IsWindows()
            ? new PluginEndpoint(PluginEndpoint.NamedPipe, @"\\.\pipe\xihan-flood-host")
            : new PluginEndpoint(PluginEndpoint.Unix, Path.Combine(_directory.FullName, "host.sock"));
        return new PluginLaunch("xihan.test.flood", script, _directory.FullName, "flood-session", [host], "xihan.test.flood#1", 1, "en-US", TimeSpan.FromSeconds(30));
    }
}
