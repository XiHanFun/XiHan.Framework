// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Caching.InMemory;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Localization.Abstractions.Locales;
using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Localization.Database.Translations;
using XiHan.Framework.Localization.InMemory;
using XiHan.Framework.Persistence.InMemory;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Localization.Database.Tests;

/// <summary>
/// 数据库 Provider 特有的行为
/// </summary>
/// <remarks>
/// 翻译优先于目录、重载与周期刷新、批量写入与删除、上限、顶替内存实现、选项解析
/// </remarks>
public sealed class DatabaseLocalizationTests
{
    /// <summary>
    /// 业务目录
    /// </summary>
    private static readonly MessageCatalog _orders = new("orders", new Dictionary<string, IReadOnlyDictionary<string, string>>
    {
        ["en-US"] = new Dictionary<string, string> { ["orders.order.not_found"] = "Order '{id}' was not found." },
        ["zh-CN"] = new Dictionary<string, string> { ["orders.order.not_found"] = "订单 '{id}' 不存在。" },
    });

    /// <summary>
    /// 启动装配了内存持久化与数据库本地化的宿主
    /// </summary>
    private static Task<TestHost> StartAsync(params KeyValuePair<string, string?>[] configuration)
        => TestHost.StartAsync(
            static b => b.UseFeature<InMemoryPersistenceFeature>().UseFeature<InMemoryLocalizationFeature>().UseFeature<InMemoryCachingFeature>().UseFeature<DatabaseLocalizationFeature>(),
            configuration,
            static services => services.AddMessageCatalog(_orders));

    [Fact]
    public async Task Translations_OverrideCatalogs_AfterReload_AndRemovalFallsBack()
    {
        await using var host = await StartAsync(new KeyValuePair<string, string?>("XiHan:Localization:Database:RefreshIntervalSeconds", "0"));
        var localizer = host.Services.GetRequiredService<IMessageLocalizer>();
        var loader = host.Services.GetRequiredService<MessageTranslationLoader>();
        // 显式 Provider 顶替默认的内存本地化
        Assert.IsType<DatabaseMessageLocalizer>(localizer);
        Assert.Same(localizer, host.Services.GetRequiredService<IMessageResolver>());
        Assert.Equal(["localization.resources"], host.App.Graph["xihan.localization.database"].SelectedCapabilities);
        Assert.Equal("订单 '1' 不存在。", localizer.Localize("orders.order.not_found", "zh-CN", MessageArguments.Of(("id", 1))));

        var written = await host.InvokeAsync(async context =>
        {
            var store = context.Services.GetRequiredService<MessageTranslationStore>();
            var results = await store.UpsertAsync(
            [
                new MessageTranslationEntry("orders.order.not_found", "zh-cn", "订单 '{id}' 找不到。"),
                new MessageTranslationEntry("orders.order.not_found", "zh-TW", "訂單 '{id}' 找不到。"),
                new MessageTranslationEntry("orders.order.not_found", "zh-CN", "订单 '{id}' 真的找不到。"),
            ], context.CancellationToken);
            Assert.All(results, static r => Assert.True(r.IsSuccess));
            Assert.Equal(3, results.Count);
            Assert.Equal(2, (await store.ListAsync(null, 0, 10, context.CancellationToken)).Count);
            Assert.Single(await store.ListAsync("zh-TW", 0, 10, context.CancellationToken));
        });
        Assert.True(written.IsSuccess);

        // 写入提交后换了版本戳，本实例不等周期刷新（这个宿主关了它）就重新加载：数据库优先，同一批里后者覆盖前者
        await WaitUntilAsync(() => localizer.Localize("orders.order.not_found", "zh-CN", MessageArguments.Of(("id", 1))) == "订单 '1' 真的找不到。");
        // 显式重新加载照样可用
        Assert.True((await loader.ReloadAsync(CancellationToken.None)).IsSuccess);
        Assert.NotNull(loader.LastLoadedAt);
        Assert.Equal(2, ((DatabaseMessageLocalizer)localizer).TranslationCount);
        Assert.Equal("订单 '1' 真的找不到。", localizer.Localize("orders.order.not_found", "zh-CN", MessageArguments.Of(("id", 1))));
        Assert.Equal("訂單 '1' 找不到。", localizer.Localize("orders.order.not_found", "zh-TW", MessageArguments.Of(("id", 1))));
        // 数据库没有的区域照常回退到目录
        Assert.Equal("Order '1' was not found.", localizer.Localize("orders.order.not_found", "ja-JP", MessageArguments.Of(("id", 1))));
        // 调用链里按 Baggage 区域也走数据库快照
        string? inside = null;
        await host.InvokeAsync(_ =>
        {
            inside = "orders.order.not_found".L(("id", 2));
            return ValueTask.CompletedTask;
        }, baggage: new Dictionary<string, string> { [BaggageKeys.Locale] = "zh-CN" });
        Assert.Equal("订单 '2' 真的找不到。", inside);

        var removed = await host.InvokeAsync(async context =>
        {
            var store = context.Services.GetRequiredService<MessageTranslationStore>();
            var results = await store.RemoveAsync([new MessageTranslationKey("orders.order.not_found", "zh-CN"), new MessageTranslationKey("orders.order.not_found", "ko-KR")], context.CancellationToken);
            Assert.True(results[0].IsSuccess);
            Assert.Equal(LocalizationErrors.TranslationNotFound, results[1].Error?.Code);
            Assert.Equal("数据库里没有翻译 'orders.order.not_found'（ko-KR）。", context.Services.GetRequiredService<IMessageLocalizer>().Localize(results[1].Error!, "zh-CN"));
        }, baggage: new Dictionary<string, string> { [BaggageKeys.Locale] = "zh-CN" });
        Assert.True(removed.IsSuccess);
        await loader.ReloadAsync(CancellationToken.None);
        Assert.Equal("订单 '1' 不存在。", localizer.Localize("orders.order.not_found", "zh-CN", MessageArguments.Of(("id", 1))));
        Assert.Equal(1, ((DatabaseMessageLocalizer)localizer).TranslationCount);
    }

    [Fact]
    public async Task OwnedCatalogs_TakeEffectAtOnce_AndTranslationsStillWin()
    {
        await using var host = await StartAsync(new KeyValuePair<string, string?>("XiHan:Localization:Database:RefreshIntervalSeconds", "0"));
        var localizer = host.Services.GetRequiredService<IMessageLocalizer>();
        var catalogs = host.Services.GetRequiredService<MessageCatalogRegistry>();
        var shipments = new MessageCatalog("shipments", new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["en-US"] = new Dictionary<string, string> { ["shipments.shipment.late"] = "Shipment '{id}' is late." },
        });

        // 数据库 Provider 同样读容器的登记表：运行期按归属登记的目录立即可见，撤回即不见
        catalogs.Add("acme.shipments", [shipments]);
        Assert.Equal("Shipment '3' is late.", localizer.Localize("shipments.shipment.late", "en-US", MessageArguments.Of(("id", 3))));

        var written = await host.InvokeAsync(async context =>
        {
            var results = await context.Services.GetRequiredService<MessageTranslationStore>().UpsertAsync([new MessageTranslationEntry("shipments.shipment.late", "en-US", "Shipment '{id}' is delayed.")], context.CancellationToken);
            Assert.True(results[0].IsSuccess);
        });
        Assert.True(written.IsSuccess);
        await WaitUntilAsync(() => localizer.Localize("shipments.shipment.late", "en-US", MessageArguments.Of(("id", 3))) == "Shipment '3' is delayed.");

        catalogs.RemoveOwnedBy("acme.shipments");
        // 库里的翻译不随目录撤回：没有目录的键仍由翻译给出
        Assert.Equal("Shipment '3' is delayed.", localizer.Localize("shipments.shipment.late", "en-US", MessageArguments.Of(("id", 3))));
    }

    [Fact]
    public async Task BackgroundRefresh_PicksUpChanges_AndHonoursTheLimit()
    {
        await using var host = await StartAsync(
            new KeyValuePair<string, string?>("XiHan:Localization:Database:RefreshIntervalSeconds", "0.05"),
            new KeyValuePair<string, string?>("XiHan:Localization:Database:MaxTranslations", "2"));
        var localizer = host.Services.GetRequiredService<DatabaseMessageLocalizer>();

        Assert.True((await host.InvokeAsync(async context =>
        {
            var store = context.Services.GetRequiredService<MessageTranslationStore>();
            await store.UpsertAsync(
            [
                new MessageTranslationEntry("orders.order.not_found", "zh-CN", "一"),
                new MessageTranslationEntry("orders.order.not_found", "zh-TW", "二"),
                new MessageTranslationEntry("orders.order.not_found", "ja-JP", "三"),
            ], context.CancellationToken);
        })).IsSuccess);

        // 不显式重载，周期刷新自己装载；上限 2 只装两条（按 Id 顺序，同一毫秒内生成的 Id 顺序不定，所以不断言是哪两条）
        await WaitUntilAsync(() => localizer.TranslationCount == 2);
        var loaded = new[] { ("zh-CN", "一"), ("zh-TW", "二"), ("ja-JP", "三") }
            .Count(pair => localizer.Find("orders.order.not_found", pair.Item1).TryGetValue(out var template) && template == pair.Item2);
        Assert.Equal(2, loaded);
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public async Task TheLimitWarning_IsLoggedOnlyWhenTranslationsWereLeftOut(int limit, bool warned)
    {
        var logs = new LogCapture();
        await using var host = await TestHost.StartAsync(
            static b => b.UseFeature<InMemoryPersistenceFeature>().UseFeature<InMemoryLocalizationFeature>().UseFeature<InMemoryCachingFeature>().UseFeature<DatabaseLocalizationFeature>(),
            [
                new KeyValuePair<string, string?>("XiHan:Localization:Database:RefreshIntervalSeconds", "0"),
                new KeyValuePair<string, string?>("XiHan:Localization:Database:MaxTranslations", limit.ToString(CultureInfo.InvariantCulture)),
            ],
            services => services.AddMessageCatalog(_orders).AddSingleton<ILoggerFactory>(logs));
        Assert.True((await host.InvokeAsync(async context => await context.Services.GetRequiredService<MessageTranslationStore>().UpsertAsync(
            [
                new MessageTranslationEntry("orders.order.not_found", "zh-CN", "一"),
                new MessageTranslationEntry("orders.order.not_found", "zh-TW", "二"),
                new MessageTranslationEntry("orders.order.not_found", "ja-JP", "三"),
            ], context.CancellationToken))).IsSuccess);

        Assert.True((await host.Services.GetRequiredService<MessageTranslationLoader>().ReloadAsync(CancellationToken.None)).IsSuccess);

        // 恰好等于上限时全部装进来了，没有要提醒的
        Assert.Equal(limit, host.Services.GetRequiredService<DatabaseMessageLocalizer>().TranslationCount);
        Assert.Equal(warned, logs.Entries.Any(static e => e.Level == LogLevel.Warning && e.Message.Contains("MaxTranslations", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task LocaleColumn_HoldsTheLongestValidLocale()
    {
        // 列长取区域名文法的上限：之前是 16，17 到 35 个字符的合法区域名在校验长度的数据库上写入失败
        var length = Assert.IsType<StringLengthAttribute>(Assert.Single(typeof(MessageTranslation).GetProperty(nameof(MessageTranslation.Locale))!.GetCustomAttributes(typeof(StringLengthAttribute), inherit: false)));
        Assert.Equal(LocaleName.MaxLength, length.MaximumLength);

        const string Longest = "sgn-Latn-US-variant1-variant2-ab123";
        Assert.Equal(LocaleName.MaxLength, Longest.Length);
        Assert.True(LocaleName.IsValid(Longest));

        await using var host = await StartAsync(new KeyValuePair<string, string?>("XiHan:Localization:Database:RefreshIntervalSeconds", "0"));
        var written = await host.InvokeAsync(async context =>
        {
            var results = await context.Services.GetRequiredService<MessageTranslationStore>().UpsertAsync([new MessageTranslationEntry("orders.order.not_found", Longest, "long")], context.CancellationToken);
            Assert.True(Assert.Single(results).IsSuccess);
        });
        Assert.True(written.IsSuccess);
        Assert.True((await host.Services.GetRequiredService<MessageTranslationLoader>().ReloadAsync(CancellationToken.None)).IsSuccess);
        Assert.True(host.Services.GetRequiredService<DatabaseMessageLocalizer>().Find("orders.order.not_found", Longest).TryGetValue(out var template));
        Assert.Equal("long", template);
    }

    [Fact]
    public void Entries_AndOptions_Validate()
    {
        Assert.Throws<ArgumentException>(static () => new MessageTranslationEntry("Bad.Key", "zh-CN", "x"));
        Assert.Throws<ArgumentException>(static () => new MessageTranslationEntry("orders.ok", "??", "x"));
        Assert.Throws<ArgumentException>(static () => new MessageTranslationEntry("orders.ok", "zh-CN", " "));
        Assert.Equal("zh-Hant-TW", new MessageTranslationKey("orders.ok", "ZH-hant-tw").Locale);

        var options = DatabaseLocalizationOptions.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["XiHan:Localization:Database:RefreshIntervalSeconds"] = "0",
            ["XiHan:Localization:Database:MaxTranslations"] = "5",
        }).Build());
        Assert.Equal((null, 5), (options.RefreshInterval, options.MaxTranslations));
        Assert.Equal(TimeSpan.FromMinutes(5), new DatabaseLocalizationOptions().RefreshInterval);
        // 版本戳核对：缺省 1 秒，0 关闭，负数是配置错误
        Assert.Equal(TimeSpan.FromSeconds(1), new DatabaseLocalizationOptions().ChangeCheckInterval);
        Assert.Equal(TimeSpan.FromSeconds(0.25), DatabaseLocalizationOptions.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["XiHan:Localization:Database:ChangeCheckIntervalSeconds"] = "0.25" }).Build()).ChangeCheckInterval);
        Assert.Null(DatabaseLocalizationOptions.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["XiHan:Localization:Database:ChangeCheckIntervalSeconds"] = "0" }).Build()).ChangeCheckInterval);
        Assert.Throws<ArgumentException>(static () => DatabaseLocalizationOptions.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["XiHan:Localization:Database:ChangeCheckIntervalSeconds"] = "-1" }).Build()));
        Assert.Throws<ArgumentOutOfRangeException>(static () => new DatabaseLocalizationOptions { ChangeCheckInterval = TimeSpan.Zero });
        Assert.Throws<ArgumentOutOfRangeException>(static () => new DatabaseLocalizationOptions { MaxTranslations = 0 });
        Assert.Throws<ArgumentException>(static () => DatabaseLocalizationOptions.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["XiHan:Localization:Database:RefreshIntervalSeconds"] = "-1" }).Build()));
        // 装不进 TimeSpan 的秒数带着配置键拒绝，不是 TimeSpan.FromSeconds 的 OverflowException
        var overflow = Assert.Throws<ArgumentException>(static () => DatabaseLocalizationOptions.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["XiHan:Localization:Database:RefreshIntervalSeconds"] = "Infinity" }).Build()));
        Assert.Contains("XiHan:Localization:Database:RefreshIntervalSeconds", overflow.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 轮询直到条件成立，最多 10 秒
    /// </summary>
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTimeOffset.UtcNow > deadline)
            {
                throw new TimeoutException("The condition did not become true in time.");
            }

            await Task.Delay(20);
        }
    }
}
