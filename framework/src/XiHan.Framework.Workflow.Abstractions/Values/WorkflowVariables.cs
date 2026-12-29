// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Instances;

namespace XiHan.Framework.Workflow.Abstractions.Values;

/// <summary>
/// 实例变量的视图
/// </summary>
/// <remarks>
/// 按名读写 JSON 值并做类型化转换；写入的值深拷贝（JSON 节点只能有一个父）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class WorkflowVariables
{
    /// <summary>
    /// 底层对象（实例的 <see cref="WorkflowInstance.Variables"/>）
    /// </summary>
    private readonly JsonObject _values;

    /// <summary>
    /// 包装一个对象
    /// </summary>
    /// <remarks>
    /// 修改直接作用于它
    /// </remarks>
    /// <param name="values">变量的底层对象，不拷贝</param>
    public WorkflowVariables(JsonObject values)
    {
        _values = values ?? throw new ArgumentNullException(nameof(values));
    }

    /// <summary>
    /// 变量名
    /// </summary>
    public IEnumerable<string> Names => _values.Select(static pair => pair.Key);

    /// <summary>
    /// 变量个数
    /// </summary>
    public int Count => _values.Count;

    /// <summary>
    /// 按名取值
    /// </summary>
    /// <remarks>
    /// 没有或值为 JSON <c>null</c> 时为 <see langword="null"/>，两者用 <see cref="Contains"/> 区分
    /// </remarks>
    public JsonNode? this[string name]
    {
        get
        {
            ArgumentNullException.ThrowIfNull(name);
            return _values.TryGetPropertyValue(name, out var value) ? value : null;
        }
    }

    /// <summary>
    /// 是否有该变量（值为 null 也算有）
    /// </summary>
    /// <param name="name">变量名</param>
    /// <returns>有该变量为真</returns>
    public bool Contains(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _values.ContainsKey(name);
    }

    /// <summary>
    /// 按名取值并转成 <typeparamref name="T"/>
    /// </summary>
    /// <remarks>
    /// 没有、值为 JSON <c>null</c> 或转不成都返回 <see langword="false"/>
    /// </remarks>
    /// <typeparam name="T">目标类型</typeparam>
    /// <param name="name">变量名</param>
    /// <param name="value">转换后的值；返回假时为缺省值</param>
    /// <returns>有值且转得成为真</returns>
    public bool TryGet<T>(string name, [MaybeNullWhen(false)] out T value)
    {
        // 没有该变量、值为 null 与类型不符在这里不区分
        if (WorkflowValues.TryConvert<T>(this[name], out var converted) && converted is not null)
        {
            value = converted;
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>
    /// 设值（深拷贝）
    /// </summary>
    /// <param name="name">变量名，不能为空白</param>
    /// <param name="value">变量值；为 <see langword="null"/> 时变量仍在，值是 JSON null</param>
    public void Set(string name, JsonNode? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _values[name] = value?.DeepClone();
    }

    /// <summary>
    /// 合并一组值（逐个深拷贝，同名覆盖）
    /// </summary>
    /// <param name="values">要合并的值；为 <see langword="null"/> 时什么都不做</param>
    public void Merge(JsonObject? values)
    {
        // 没有要合并的
        if (values is null)
        {
            return;
        }

        foreach (var (name, value) in values)
        {
            _values[name] = value?.DeepClone();
        }
    }

    /// <summary>
    /// 删除变量
    /// </summary>
    /// <param name="name">变量名</param>
    /// <returns>删掉了为真；本来就没有为假</returns>
    public bool Remove(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _values.Remove(name);
    }

    /// <summary>
    /// 深拷贝快照
    /// </summary>
    /// <returns>互不影响的副本</returns>
    public JsonObject Snapshot() => (JsonObject)_values.DeepClone();

    /// <summary>
    /// 底层对象
    /// </summary>
    /// <remarks>
    /// 不拷贝；表达式求值用
    /// </remarks>
    /// <returns>底层对象本身，改它就是改变量</returns>
    public JsonObject AsJsonObject() => _values;
}
