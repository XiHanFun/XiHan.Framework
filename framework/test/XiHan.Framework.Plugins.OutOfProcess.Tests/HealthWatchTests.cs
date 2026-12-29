// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Concurrent;
using XiHan.Framework.Plugins.OutOfProcess.Tests.Fixtures;

namespace XiHan.Framework.Plugins.OutOfProcess.Tests;

/// <summary>
/// 停止插件时健康监视干净地结束
/// </summary>
/// <remarks>
/// 监视没有人等它：漏出来的异常只会在垃圾回收时以未观察的任务异常冒出来
/// </remarks>
public sealed class HealthWatchTests
{
    [Fact]
    public async Task StoppingAPlugin_EndsTheHealthWatch_WithoutAnUnobservedException()
    {
        var unobserved = new ConcurrentQueue<string>();
        // 同一进程里别的用例也会触发这个事件：只收健康监视抛出来的
        void Collect(object? sender, UnobservedTaskExceptionEventArgs arguments)
        {
            var text = arguments.Exception.ToString();
            if (text.Contains("WatchHealthAsync", StringComparison.Ordinal))
            {
                unobserved.Enqueue(text);
            }
        }

        TaskScheduler.UnobservedTaskException += Collect;
        try
        {
            await using (await EchoPluginHost.StartAsync())
            {
                // 启动完成后健康推送已经打开，释放宿主时取消它
            }

            // 出错的任务没有引用之后，终结器才报告：多回收几次
            for (var round = 0; round < 10 && unobserved.IsEmpty; round++)
            {
                await Task.Delay(50);
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= Collect;
        }

        Assert.Empty(unobserved);
    }
}
