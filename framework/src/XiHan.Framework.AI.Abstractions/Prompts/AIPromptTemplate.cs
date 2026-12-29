// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Prompts;

/// <summary>
/// 提示词模板：占位符 <c>{name}</c>，<c>{{</c> / <c>}}</c> 转义成字面量
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record AIPromptTemplate
{
    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="name">模板名，须合乎 AI 名字文法</param>
    /// <param name="template">模板正文</param>
    /// <param name="description">给人看的说明；没有时为 <see langword="null"/></param>
    public AIPromptTemplate(string name, string template, string? description = null)
    {
        Name = AIIdentifiers.ValidateName(name, nameof(name));
        Template = template ?? throw new ArgumentNullException(nameof(template));
        Description = description;
    }

    /// <summary>
    /// 名字
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// 模板
    /// </summary>
    public string Template { get; }

    /// <summary>
    /// 说明
    /// </summary>
    public string? Description { get; }

    /// <summary>
    /// 模板引用的参数名（去重、按出现顺序）
    /// </summary>
    public IReadOnlyList<string> Placeholders
    {
        get
        {
            var names = new List<string>();
            var position = 0;
            // 从头逐个找占位符，同名的只记第一次
            while (TryNextPlaceholder(Template, ref position, out var name))
            {
                if (!names.Contains(name, StringComparer.Ordinal))
                {
                    names.Add(name);
                }
            }

            return names;
        }
    }

    /// <summary>
    /// 渲染
    /// </summary>
    /// <remarks>
    /// 缺参数 → <see cref="AIErrors.RequestInvalid"/>。值按不变文化转字符串，<see langword="null"/> 为空串
    /// </remarks>
    /// <param name="arguments">占位符名到值；模板没有占位符时可以为 <see langword="null"/></param>
    /// <returns>填好值的文本；缺参数时为校验错误</returns>
    public Result<string> Render(IReadOnlyDictionary<string, object?>? arguments = null)
    {
        var builder = new StringBuilder(Template.Length);
        var position = 0;
        // 逐字符扫描：遇到大括号按转义或占位符处理，其余原样输出
        while (position < Template.Length)
        {
            var c = Template[position];
            if (c == '{')
            {
                // 两个左大括号是转义，输出一个
                if (position + 1 < Template.Length && Template[position + 1] == '{')
                {
                    builder.Append('{');
                    position += 2;
                    continue;
                }

                var close = Template.IndexOf('}', position + 1);
                // 左大括号没有配对的右括号：从这里到结尾按普通文本输出
                if (close < 0)
                {
                    builder.Append(Template, position, Template.Length - position);
                    break;
                }

                var name = Template[(position + 1)..close].Trim();
                // 占位符没有对应的值：报出模板名与参数名，不留空
                if (arguments is null || !arguments.TryGetValue(name, out var value))
                {
                    return Error.Validation(AIErrors.RequestInvalid, AIMessages.PromptArgumentMissing, MessageArguments.Of(("name", Name), ("argument", name)));
                }

                builder.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                position = close + 1;
                continue;
            }

            // 两个右大括号是转义，输出一个
            if (c == '}' && position + 1 < Template.Length && Template[position + 1] == '}')
            {
                builder.Append('}');
                position += 2;
                continue;
            }

            builder.Append(c);
            position++;
        }

        return builder.ToString();
    }

    /// <summary>
    /// 从 <paramref name="position"/> 起找下一个占位符
    /// </summary>
    /// <param name="template">模板正文</param>
    /// <param name="position">开始查找的位置；返回时移到这个占位符之后，找不到时移到结尾</param>
    /// <param name="name">找到的占位符名；没找到时为空串</param>
    /// <returns>找到为真</returns>
    private static bool TryNextPlaceholder(string template, ref int position, out string name)
    {
        name = string.Empty;
        // 规则与渲染一致：跳过转义，没配对的左大括号不算占位符
        while (position < template.Length)
        {
            var open = template.IndexOf('{', position);
            // 后面没有左大括号了：没有更多占位符
            if (open < 0)
            {
                position = template.Length;
                return false;
            }

            // 两个左大括号是转义，跳过继续找
            if (open + 1 < template.Length && template[open + 1] == '{')
            {
                position = open + 2;
                continue;
            }

            var close = template.IndexOf('}', open + 1);
            // 没有配对的右括号：渲染时按普通文本处理，这里也到此为止
            if (close < 0)
            {
                position = template.Length;
                return false;
            }

            name = template[(open + 1)..close].Trim();
            position = close + 1;
            return true;
        }

        return false;
    }
}
