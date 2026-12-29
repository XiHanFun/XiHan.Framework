// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Testing;
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Engine;

namespace XiHan.Framework.Workflow.InMemory.Tests;

/// <summary>
/// 保留期的极端取值
/// </summary>
public sealed class WorkflowRetentionTests
{
    [Theory]
    [InlineData("1e300")]
    [InlineData("10675200")]
    public void RetentionDays_BeyondATimeSpan_IsRejectedWithTheKey(string days)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new($"{WorkflowOptions.ConfigurationSection}:RetentionDays", days)]).Build();

        var exception = Assert.ThrowsAny<ArgumentException>(() => WorkflowOptions.FromConfiguration(configuration));

        Assert.Contains($"{WorkflowOptions.ConfigurationSection}:RetentionDays", exception.Message, StringComparison.Ordinal);
        Assert.Contains(days, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RetentionLongerThanTheCalendar_PurgesNothing()
    {
        var logs = new LogCapture();
        await using var host = await TestHost.StartAsync(
            static b => b.UseFeature<InMemoryWorkflowFeature>(),
            [new($"{InMemoryWorkflowOptions.ConfigurationSection}:PollIntervalSeconds", "3600"), new($"{WorkflowOptions.ConfigurationSection}:RetentionDays", "10000000")],
            services => services.AddSingleton<ILoggerFactory>(logs));

        Assert.Equal(0, await host.Services.GetRequiredService<DueBookmarkPoller>().HousekeepAsync(CancellationToken.None));
        Assert.DoesNotContain(logs.Entries, static entry => entry.Level >= LogLevel.Warning);
    }
}
