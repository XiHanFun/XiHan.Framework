// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Tools;

/// <summary>
/// 工具目录的实现（单例）
/// </summary>
/// <remarks>
/// 构造时从登记表与显式登记建表，工具名不合法或重复以 <see cref="AIErrors.RequestInvalid"/> 失败
/// </remarks>
internal sealed class AIToolCatalog : IAIToolCatalog
{
    /// <summary>
    /// 没有请求 Schema 时的输入 Schema
    /// </summary>
    private const string DefaultInputSchema = """{"type":"object"}""";

    /// <summary>
    /// 名字 → 条目
    /// </summary>
    private readonly SortedDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>
    /// 调用器
    /// </summary>
    private readonly IOperationInvoker _invoker;

    /// <summary>
    /// 作用域工厂
    /// </summary>
    private readonly IServiceScopeFactory _scopes;

    /// <summary>
    /// 本地化器（可无）
    /// </summary>
    private readonly IMessageLocalizer? _localizer;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="options">AI 子系统选项，<c>Tools</c> 里可以改写操作的工具名</param>
    /// <param name="registry">操作登记表</param>
    /// <param name="invoker">操作调用器</param>
    /// <param name="scopes">作用域工厂，每次工具调用开一个新作用域</param>
    /// <param name="registered">应用用 <c>AddAITool</c> 登记的工具</param>
    /// <param name="localizer">本地化器；为 <see langword="null"/> 时操作工具没有描述，错误文案不翻译</param>
    public AIToolCatalog(AIOptions options, OperationRegistry registry, IOperationInvoker invoker, IServiceScopeFactory scopes, IEnumerable<AITool> registered, IMessageLocalizer? localizer = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(registered);
        _invoker = invoker ?? throw new ArgumentNullException(nameof(invoker));
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _localizer = localizer;
        // 第一步：收下应用显式登记的工具，名字用工具自带的
        foreach (var tool in registered)
        {
            Add(tool.Name, new Entry(tool.Name, tool, null, default, null), tool.GetType().FullName ?? tool.Name);
        }

        // 第二步：把声明对 AI 公开的操作逐个变成工具
        foreach (var descriptor in registry.ExposedTo(Expose.Ai))
        {
            // 内部稳定性的操作只供进程内调用，不交给模型
            if (descriptor.Contract.Stability == Stability.Internal)
            {
                continue;
            }

            // 工具名：配置里改写过就用改写的，否则由资源与动词推导
            var name = options.Tools.TryGetValue(descriptor.Id, out var overridden) ? overridden : AIToolNameConvention.Derive(descriptor.Contract);
            // 名字不合模型 API 的文法：启动失败，提示用配置改写
            if (!AIIdentifiers.IsValidToolName(name))
            {
                throw new FrameworkException(AIErrors.RequestInvalid, string.Format(CultureInfo.InvariantCulture, "Tool name '{0}' derived for operation '{1}' is not valid; override it with '{2}:Tools:{1}'.", name, descriptor.Id, AIOptions.ConfigurationSection));
            }

            // 请求没有对象 Schema 时用一个空对象 Schema，模型仍能调用它
            var schema = ParseObjectSchema(descriptor.Schema?.Request) ?? ParseObjectSchema(DefaultInputSchema)!.Value;
            Add(name, new Entry(name, null, descriptor, schema, ParseObjectSchema(descriptor.Schema?.Response)), descriptor.Id);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<AITool> All() => _entries.Values.Select(entry => Declare(entry, DefaultLocale())).ToList();

    /// <inheritdoc />
    public Maybe<AITool> Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _entries.TryGetValue(name, out var entry) ? Maybe.Some(Declare(entry, DefaultLocale())) : Maybe.None<AITool>();
    }

    /// <inheritdoc />
    public IReadOnlyList<AITool> Bind(InvocationContext caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var locale = _localizer?.Options.Resolve(caller);
        return _entries.Values.Select(entry => entry.Tool ?? new OperationAIFunction(entry.Name, Describe(entry.Descriptor!, locale), entry.Schema, entry.ReturnSchema, entry.Descriptor!, _invoker, _scopes, _localizer, caller)).ToList();
    }

    /// <summary>
    /// 加一条，名字重复即失败
    /// </summary>
    /// <param name="name">工具名</param>
    /// <param name="entry">条目</param>
    /// <param name="owner">来源：操作 ID 或显式工具的类型名，撞名时写进错误</param>
    private void Add(string name, Entry entry, string owner)
    {
        if (_entries.TryGetValue(name, out var existing))
        {
            var first = existing.Descriptor?.Id ?? existing.Tool?.GetType().FullName ?? name;
            // 启动失败：文案取消息目录（十种区域），参数带出撞名的两方
            Result.Failure(Error.Validation(AIErrors.RequestInvalid, AIMessages.ToolDuplicate, MessageArguments.Of(("name", name), ("first", first), ("second", owner)))).ThrowIfFailure();
        }

        _entries.Add(name, entry);
    }

    /// <summary>
    /// 声明：显式工具原样，操作工具为不可调用的声明
    /// </summary>
    /// <param name="entry">条目</param>
    /// <param name="locale">描述用的区域；为 <see langword="null"/> 时不带描述</param>
    /// <returns>工具的声明</returns>
    private AITool Declare(Entry entry, string? locale)
        => entry.Tool ?? AIFunctionFactory.CreateDeclaration(entry.Name, Describe(entry.Descriptor!, locale), entry.Schema, entry.ReturnSchema);

    /// <summary>
    /// 操作描述
    /// </summary>
    /// <remarks>
    /// 消息目录里 <c>&lt;操作 ID&gt;.description</c> 按区域翻译；没有为空
    /// </remarks>
    /// <param name="descriptor">操作描述符</param>
    /// <param name="locale">描述用的区域；为 <see langword="null"/> 时不翻译</param>
    /// <returns>操作描述；没有本地化器、没有区域或目录里没有这一条时为 <see langword="null"/></returns>
    private string? Describe(OperationDescriptor descriptor, string? locale)
    {
        // 没有本地化器或区域：工具不带描述
        if (_localizer is null || locale is null)
        {
            return null;
        }

        var key = AIToolNameConvention.DescriptionKeyOf(descriptor.Id);
        return MessageTemplate.IsValidKey(key) && _localizer.Find(key, locale).TryGetValue(out var text) ? text : null;
    }

    /// <summary>
    /// 默认区域
    /// </summary>
    /// <returns>默认区域；没有本地化器时为 <see langword="null"/></returns>
    private string? DefaultLocale() => _localizer?.Options.DefaultLocale;

    /// <summary>
    /// 只接受对象 Schema
    /// </summary>
    /// <param name="schema">JSON Schema 文本；没有时为 <see langword="null"/></param>
    /// <returns>根类型为 <c>object</c> 的 Schema；没有或是别的类型时为 <see langword="null"/></returns>
    private static JsonElement? ParseObjectSchema(string? schema)
    {
        // 操作没有声明这个 Schema
        if (schema is null)
        {
            return null;
        }

        // JsonDocument 用完即释放，返回的是克隆出来的元素
        using var document = JsonDocument.Parse(schema);
        var root = document.RootElement;
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && string.Equals(type.GetString(), "object", StringComparison.Ordinal)
            ? root.Clone()
            : null;
    }

    /// <summary>
    /// 一条工具：显式工具或操作
    /// </summary>
    /// <param name="Name">工具名</param>
    /// <param name="Tool">显式登记的工具；是操作工具时为 <see langword="null"/></param>
    /// <param name="Descriptor">操作描述符；是显式工具时为 <see langword="null"/></param>
    /// <param name="Schema">输入 Schema，只有操作工具用到</param>
    /// <param name="ReturnSchema">输出 Schema；没有时为 <see langword="null"/></param>
    private sealed record Entry(string Name, AITool? Tool, OperationDescriptor? Descriptor, JsonElement Schema, JsonElement? ReturnSchema);
}
