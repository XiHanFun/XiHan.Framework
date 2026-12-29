// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Cli.Migration;

/// <summary>
/// 一次迁移运行的共享状态
/// </summary>
/// <remarks>
/// 结果，规则自己的跨文件事实，以及规则登记、由编排器在改写回写之后执行的生成、删除与改名
/// </remarks>
internal sealed class MigrationSession
{
    /// <summary>
    /// 规则自己的跨文件事实，按状态类型各一份
    /// </summary>
    private readonly Dictionary<Type, object> _states = [];

    /// <summary>
    /// 全部结果，按产生顺序
    /// </summary>
    public List<MigrationFinding> Findings { get; } = [];

    /// <summary>
    /// 要写出的生成文件
    /// </summary>
    /// <remarks>
    /// 绝对路径 → 文本；经 <see cref="Generate"/> 登记
    /// </remarks>
    public Dictionary<string, string> GeneratedFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 运行结束时要删除的文件（已转换的旧文件）
    /// </summary>
    /// <remarks>
    /// 与生成文件同路径的不删
    /// </remarks>
    public HashSet<string> Deletions { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 要改名的文件
    /// </summary>
    /// <remarks>
    /// 原绝对路径 → 新绝对路径；目标已存在时不改
    /// </remarks>
    public Dictionary<string, string> Renames { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 迁移根目录（由编排器设置）
    /// </summary>
    /// <remarks>
    /// 报告里的相对路径据此计算
    /// </remarks>
    public string Root { get; set; } = string.Empty;

    /// <summary>
    /// 各项目目录的换行符（取项目里第一个读入的文件）
    /// </summary>
    public Dictionary<string, string> ProjectNewLines { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 项目的换行符
    /// </summary>
    /// <remarks>
    /// 没记录过用环境默认。生成文件按它写换行
    /// </remarks>
    /// <param name="projectDirectory">项目目录的绝对路径</param>
    /// <returns>换行符</returns>
    public string ProjectNewLine(string projectDirectory) => ProjectNewLines.GetValueOrDefault(projectDirectory, Environment.NewLine);

    /// <summary>
    /// 相对根目录的报告路径（<c>/</c> 分隔）
    /// </summary>
    /// <param name="absolutePath">文件的绝对路径</param>
    /// <returns>以 <c>/</c> 分隔的相对路径</returns>
    public string RelativePath(string absolutePath) => Path.GetRelativePath(Root, absolutePath).Replace('\\', '/');

    /// <summary>
    /// 规则的跨文件事实：同一状态类型每次运行一份，第一次取时创建
    /// </summary>
    /// <remarks>规则集是静态登记的，规则实例跨运行复用，所以事实不能存在规则实例上，只能存在会话里</remarks>
    /// <typeparam name="TState">规则自己的状态类型</typeparam>
    /// <returns>本次运行里该类型唯一的一份状态</returns>
    public TState StateOf<TState>()
        where TState : class, new()
    {
        // 本次运行第一次取：新建一份并留着，后面取到的是同一份
        if (!_states.TryGetValue(typeof(TState), out var state))
        {
            state = new TState();
            _states[typeof(TState)] = state;
        }

        return (TState)state;
    }

    /// <summary>
    /// 记一次改动
    /// </summary>
    /// <param name="rule">规则编号</param>
    /// <param name="file">发生改动的文件</param>
    /// <param name="line">1 起的行号</param>
    public void Changed(string rule, MigrationFile file, int line) => Findings.Add(new MigrationFinding(rule, file.RelativePath, line, string.Empty, IsMarker: false));

    /// <summary>
    /// 记一个标记
    /// </summary>
    /// <param name="rule">规则编号</param>
    /// <param name="file">要标记的文件</param>
    /// <param name="line">1 起的行号</param>
    /// <param name="message">留给人看的说明</param>
    public void Marked(string rule, MigrationFile file, int line, string message) => Findings.Add(new MigrationFinding(rule, file.RelativePath, line, message, IsMarker: true));

    /// <summary>
    /// 登记一个生成文件
    /// </summary>
    /// <remarks>
    /// 磁盘上已有完全相同的内容时不登记、不算改动（再跑一遍零改动），否则记在该规则下一次改动（行号 0）
    /// </remarks>
    /// <param name="rule">规则编号</param>
    /// <param name="absolutePath">生成文件的绝对路径</param>
    /// <param name="content">生成文件的全文</param>
    /// <returns>是否登记（内容有变化）</returns>
    public bool Generate(string rule, string absolutePath, string content)
    {
        // 同一次运行里后登记的覆盖先登记的；与磁盘比较只看最终要写出的内容
        if (File.Exists(absolutePath) && string.Equals(File.ReadAllText(absolutePath), content, StringComparison.Ordinal))
        {
            return false;
        }

        GeneratedFiles[absolutePath] = content;
        Findings.Add(new MigrationFinding(rule, RelativePath(absolutePath), 0, string.Empty, IsMarker: false));
        return true;
    }
}
