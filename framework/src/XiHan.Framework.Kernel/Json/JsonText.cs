// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Buffers;
using System.Text.Json;
using System.Text.Unicode;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Json;

/// <summary>
/// XiHan 读取 JSON 文本的共同检查
/// </summary>
/// <remarks>
/// 操作载荷、清单与消息信封在交给反序列化之前都先过这一遍（RFC-0001「JSON 文本」，ADR-0236）：语法按 RFC 8259（不允许注释、尾逗号、BOM 与多个根值），嵌套不超过 64 层，字符串与成员名必须是合法的 Unicode（没有非法 UTF-8，没有孤立的代理项转义），任何一层都不能有重复的成员名。
/// 语法错误不论出现在哪里都优先于重复成员，所以遇到重复成员也读到末尾；各语言的解析器报告语法错误的位置不同，这里统一只给 <c>$</c>。
/// 公开给内核之外读 XiHan JSON 文本的包共用（消息信封的结构化 JSON，ADR-0283）：同一道检查只有这一份实现。规则由规范定死，所以没有选项（ADR-0291）。
/// 类型化的响应写成载荷之后也过这一遍（ADR-0319），每次调用都走，所以按层复用状态、只在找到重复成员时才拼路径
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class JsonText
{
    /// <summary>
    /// 最大嵌套层数
    /// </summary>
    /// <remarks>
    /// 最外层的对象或数组是第 1 层。检查通过之后再交给 <see cref="JsonDocument"/> 的调用方用它作 <see cref="JsonDocumentOptions.MaxDepth"/>。
    /// 值由规范定死，常量会编译进调用方
    /// </remarks>
    public const int MaxDepth = 64;

    /// <summary>
    /// 清空复用的成员名集合的上限
    /// </summary>
    /// <remarks>
    /// 清空的代价随集合的容量走：装过更多成员的集合不留，免得一个大对象之后同一层的每个小对象都要清一遍大容量
    /// </remarks>
    private const int ReusedNames = 64;

    /// <summary>
    /// 找出 UTF-8 JSON 文本没有通过检查的第一个问题
    /// </summary>
    /// <remarks>
    /// 有语法错误（<see cref="JsonTextProblemKind"/> 除 <see cref="JsonTextProblemKind.DuplicateMember"/> 之外的种类）时报文本里第一处语法错误，路径是 <c>$</c>；没有语法错误时报第一处重复成员。
    /// 文本按 UTF-8 读：.NET 字符串由调用方先编码，编码不出的（孤立的代理项字符）由调用方按语法错误处理
    /// </remarks>
    /// <param name="utf8">UTF-8 编码的文本，不带 BOM</param>
    /// <returns>通过时无值；否则是第一个问题</returns>
    public static Maybe<JsonTextProblem> FindProblem(ReadOnlySpan<byte> utf8)
    {
        // 读取器的上限比规范多一层：第 65 层由这里报成嵌套过深，而不是被读取器当成一般的语法错误
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { MaxDepth = MaxDepth + 1 });

        // 每层一格、按层复用：容器起始记号的深度就是它所在的层，层里的成员与元素深一级
        var levels = new Level[8];
        string? duplicate = null;
        try
        {
            // 逐个记号读：语法由读取器检查，嵌套、文本合法性与重复成员在这里检查
            while (reader.Read())
            {
                var depth = reader.CurrentDepth;
                switch (reader.TokenType)
                {
                    case JsonTokenType.StartObject:
                    case JsonTokenType.StartArray:
                        // 这个容器已是第 65 层：超过规范的 64 层
                        if (depth == MaxDepth)
                        {
                            return Syntax(JsonTextProblemKind.NestingTooDeep);
                        }

                        // 层数超过已分配的格子：按两倍扩容
                        if (depth == levels.Length)
                        {
                            Array.Resize(ref levels, depth * 2);
                        }

                        ref var level = ref levels[depth];
                        // 数组：从第 0 项开始数，没有成员名要记
                        if (reader.TokenType == JsonTokenType.StartArray)
                        {
                            level.Index = 0;
                            break;
                        }

                        // 对象的下标记成 -1：拼路径时按成员名写
                        level.Index = -1;
                        // 这一层还没有集合，或留下的集合装过太多名字：换一个新的
                        if (level.Names is null || level.Names.Count > ReusedNames)
                        {
                            level.Names = new HashSet<string>(StringComparer.Ordinal);
                        }
                        else
                        {
                            // 同一层的上一个对象用过的集合清空后复用
                            level.Names.Clear();
                        }

                        break;
                    case JsonTokenType.PropertyName:
                        // 成员名本身不是合法文本：属于语法错误，立即返回
                        if (FindTextProblem(ref reader) is { } nameProblem)
                        {
                            return Syntax(nameProblem);
                        }

                        // 核对过的名字取值不会再失败；重复成员按还原转义后的名字比较
                        var name = reader.GetString()!;
                        ref var owner = ref levels[depth - 1];
                        owner.Name = name;
                        // 重复的成员名只记第一处，继续往下读：后面若有语法错误要优先报
                        if (!owner.Names!.Add(name) && duplicate is null)
                        {
                            duplicate = JsonPath.Member(PathOf(levels, depth - 1), name);
                        }

                        break;
                    case JsonTokenType.String:
                        // 字符串值不是合法文本：同样是语法错误
                        if (FindTextProblem(ref reader) is { } valueProblem)
                        {
                            return Syntax(valueProblem);
                        }

                        Advance(levels, depth - 1);
                        break;
                    default:
                        // 结束记号与它的起始记号同一深度，读完的是上一层里的一个值
                        Advance(levels, depth - 1);
                        break;
                }
            }
        }
        catch (JsonException)
        {
            // 读取器发现语法错误
            return Syntax(JsonTextProblemKind.Syntax);
        }

        // 语法没有问题：有重复成员就报第一处，否则通过
        return duplicate is null ? Maybe.None<JsonTextProblem>() : Maybe.Some(new JsonTextProblem { Kind = JsonTextProblemKind.DuplicateMember, Path = duplicate });
    }

    /// <summary>
    /// 当前的字符串或成员名不是合法 Unicode 的种类
    /// </summary>
    /// <remarks>
    /// <see cref="Utf8JsonReader.Read"/> 不校验字符串内容。先核对原始字节：转义都是 ASCII，不影响 UTF-8 是否合法；字节合法时只有带转义的才可能还原失败，失败的只剩不成对的代理项转义。
    /// 没有代理项转义的不还原，有的还原到租来的缓冲里，不为每个带转义的字符串分配
    /// </remarks>
    /// <param name="reader">停在字符串或成员名上的读取器</param>
    /// <returns>合法时为 <see langword="null"/>；否则是问题的种类</returns>
    private static JsonTextProblemKind? FindTextProblem(ref Utf8JsonReader reader)
    {
        var value = reader.ValueSpan;
        // 原始字节不是合法的 UTF-8
        if (!Utf8.IsValid(value))
        {
            return JsonTextProblemKind.InvalidUtf8;
        }

        // 代理项转义的头一位十六进制数字总是 D：没有这样的转义就不用还原
        if (!reader.ValueIsEscaped || (value.IndexOf("\\uD"u8) < 0 && value.IndexOf("\\ud"u8) < 0))
        {
            return null;
        }

        var buffer = ArrayPool<byte>.Shared.Rent(value.Length);
        try
        {
            _ = reader.CopyString(buffer);
            return null;
        }
        catch (InvalidOperationException)
        {
            // 还原对不成对的代理项转义抛出 InvalidOperationException；非法的 UTF-8 已在上面拦下
            return JsonTextProblemKind.LoneSurrogate;
        }
        finally
        {
            // 缓冲是租来的，无论结果如何都要归还
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// 语法错误的结果
    /// </summary>
    /// <remarks>
    /// 各语言的解析器报告语法错误的位置不同，路径一律是 <c>$</c>
    /// </remarks>
    /// <param name="kind">语法错误的种类</param>
    /// <returns>带种类、路径为 <c>$</c> 的问题</returns>
    private static Maybe<JsonTextProblem> Syntax(JsonTextProblemKind kind) => Maybe.Some(new JsonTextProblem { Kind = kind, Path = JsonPath.Root });

    /// <summary>
    /// 第几层容器的路径
    /// </summary>
    /// <remarks>
    /// 由外向里，对象按正在读的成员名、数组按正在读的下标逐层拼出
    /// </remarks>
    /// <param name="levels">各层容器的状态，由外向里</param>
    /// <param name="depth">容器所在的层，0 是最外层</param>
    /// <returns>该容器的路径</returns>
    private static string PathOf(Level[] levels, int depth)
    {
        var path = JsonPath.Root;
        for (var i = 0; i < depth; i++)
        {
            path = levels[i].Index < 0 ? JsonPath.Member(path, levels[i].Name!) : JsonPath.Index(path, levels[i].Index);
        }

        return path;
    }

    /// <summary>
    /// 一个值读完：所在的是数组时下标前移
    /// </summary>
    /// <param name="levels">各层容器的状态，由外向里</param>
    /// <param name="depth">刚读完的值所在容器的层；为负表示读完的是根值</param>
    private static void Advance(Level[] levels, int depth)
    {
        // 所在的是数组才需要移动下标；对象靠下一个成员名定位，根值没有容器
        if (depth >= 0 && levels[depth].Index >= 0)
        {
            levels[depth].Index++;
        }
    }

    /// <summary>
    /// 正在读的一层对象或数组
    /// </summary>
    private struct Level
    {
        /// <summary>
        /// 对象已出现的成员名
        /// </summary>
        /// <remarks>
        /// 同一层的对象复用，数组不用
        /// </remarks>
        public HashSet<string>? Names;

        /// <summary>
        /// 对象里最近读到的成员名
        /// </summary>
        public string? Name;

        /// <summary>
        /// 数组里下一项的下标
        /// </summary>
        /// <remarks>
        /// 对象是 -1
        /// </remarks>
        public int Index;
    }
}
