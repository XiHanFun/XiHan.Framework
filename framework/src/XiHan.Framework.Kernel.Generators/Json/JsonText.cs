// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text;

namespace XiHan.Framework.Kernel.Generators.Json;

/// <summary>
/// 极简 JSON 文本拼装
/// </summary>
/// <remarks>
/// 生成器运行在 netstandard2.0 的编译器进程里，不依赖 System.Text.Json
/// </remarks>
internal sealed class JsonText
{
    /// <summary>
    /// 输出缓冲
    /// </summary>
    private readonly StringBuilder _builder = new();

    /// <summary>
    /// 每层容器是否已写过成员（决定是否先写逗号）
    /// </summary>
    private readonly Stack<bool> _hasMembers = new();

    /// <summary>
    /// 开始对象
    /// </summary>
    /// <param name="name">成员名；在数组里或作为最外层时为 <see langword="null"/></param>
    /// <returns>自身，便于连写</returns>
    public JsonText StartObject(string? name = null)
    {
        Prefix(name);
        _builder.Append('{');
        _hasMembers.Push(false);
        return this;
    }

    /// <summary>
    /// 结束对象
    /// </summary>
    /// <returns>自身，便于连写</returns>
    public JsonText EndObject()
    {
        _hasMembers.Pop();
        _builder.Append('}');
        return this;
    }

    /// <summary>
    /// 开始数组
    /// </summary>
    /// <param name="name">成员名；在数组里时为 <see langword="null"/></param>
    /// <returns>自身，便于连写</returns>
    public JsonText StartArray(string? name = null)
    {
        Prefix(name);
        _builder.Append('[');
        _hasMembers.Push(false);
        return this;
    }

    /// <summary>
    /// 结束数组
    /// </summary>
    /// <returns>自身，便于连写</returns>
    public JsonText EndArray()
    {
        _hasMembers.Pop();
        _builder.Append(']');
        return this;
    }

    /// <summary>
    /// 写字符串成员或数组元素
    /// </summary>
    /// <param name="name">成员名；写数组元素时为 <see langword="null"/></param>
    /// <param name="value">未转义的字符串值</param>
    /// <returns>自身，便于连写</returns>
    public JsonText String(string? name, string value)
    {
        Prefix(name);
        WriteString(value);
        return this;
    }

    /// <summary>
    /// 写布尔成员
    /// </summary>
    /// <param name="name">成员名</param>
    /// <param name="value">值</param>
    /// <returns>自身，便于连写</returns>
    public JsonText Boolean(string name, bool value)
    {
        Prefix(name);
        _builder.Append(value ? "true" : "false");
        return this;
    }

    /// <summary>
    /// 写数字成员或数组元素
    /// </summary>
    /// <param name="name">成员名；写数组元素时为 <see langword="null"/></param>
    /// <param name="value">值</param>
    /// <returns>自身，便于连写</returns>
    public JsonText Number(string? name, long value)
    {
        Prefix(name);
        _builder.Append(value.ToString(CultureInfo.InvariantCulture));
        return this;
    }

    /// <summary>
    /// 写已经是合法 JSON 的片段
    /// </summary>
    /// <param name="name">成员名；写数组元素或直接拼接多个成员时为 <see langword="null"/></param>
    /// <param name="json">合法的 JSON 片段，原样写入，不检查</param>
    /// <returns>自身，便于连写</returns>
    public JsonText Raw(string? name, string json)
    {
        Prefix(name);
        _builder.Append(json);
        return this;
    }

    /// <inheritdoc />
    public override string ToString() => _builder.ToString();

    /// <summary>
    /// 写逗号与成员名
    /// </summary>
    /// <param name="name">成员名；为 <see langword="null"/> 时只处理逗号</param>
    private void Prefix(string? name)
    {
        // 在某个容器里：不是第一个成员就先写逗号，并把这一层标成已有成员
        if (_hasMembers.Count > 0)
        {
            if (_hasMembers.Peek())
            {
                _builder.Append(',');
            }

            _hasMembers.Pop();
            _hasMembers.Push(true);
        }

        // 对象成员要写名字；数组元素与最外层没有名字
        if (name is not null)
        {
            WriteString(name);
            _builder.Append(':');
        }
    }

    /// <summary>
    /// 写带转义的 JSON 字符串
    /// </summary>
    /// <param name="value">未转义的字符串</param>
    private void WriteString(string value)
    {
        _builder.Append('"');
        // 逐字符转义：引号、反斜杠与常见空白用短写
        foreach (var c in value)
        {
            switch (c)
            {
                case '"':
                    _builder.Append("\\\"");
                    break;
                case '\\':
                    _builder.Append("\\\\");
                    break;
                case '\n':
                    _builder.Append("\\n");
                    break;
                case '\r':
                    _builder.Append("\\r");
                    break;
                case '\t':
                    _builder.Append("\\t");
                    break;
                default:
                    // 其余控制字符 JSON 不允许直接出现，写成 \uXXXX
                    if (c < ' ')
                    {
                        _builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        // 其他字符（含中文）原样写出
                        _builder.Append(c);
                    }

                    break;
            }
        }

        _builder.Append('"');
    }
}
