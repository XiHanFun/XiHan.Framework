// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Cli.Migration;

/// <summary>
/// 一条迁移规则（<c>spec/migration/README.md</c>）
/// </summary>
/// <remarks>
/// 按路径决定是否处理，对文本施加改写并把结果记进会话
/// </remarks>
internal abstract class MigrationFixer
{
    /// <summary>
    /// 规则编号，如 <c>V1-01</c>
    /// </summary>
    /// <remarks>
    /// 同一编号可以由多个规则实例承担，报告按编号合并
    /// </remarks>
    public abstract string Id { get; }

    /// <summary>
    /// 是否处理该文件
    /// </summary>
    /// <remarks>
    /// 只看路径，此时文件还没读入
    /// </remarks>
    /// <param name="file">要判断的文件，换行符在这时还是占位值</param>
    /// <returns>由本规则处理时为真</returns>
    public abstract bool Handles(MigrationFile file);

    /// <summary>
    /// 第一遍
    /// </summary>
    /// <remarks>
    /// 在改写任何文件之前看一遍原文，收集跨文件事实；默认什么都不做
    /// </remarks>
    /// <param name="file">正在扫描的文件</param>
    /// <param name="text">文件的原文</param>
    /// <param name="session">本次迁移的共享状态，跨文件的事实记在这里</param>
    public virtual void Scan(MigrationFile file, string text, MigrationSession session)
    {
    }

    /// <summary>
    /// 扫描完全部文件、改写任何文件之前调用一次
    /// </summary>
    /// <remarks>
    /// 按跨文件事实做决定；默认什么都不做
    /// </remarks>
    /// <param name="session">本次迁移的共享状态</param>
    public virtual void Prepare(MigrationSession session)
    {
    }

    /// <summary>
    /// 施加改写，返回新文本
    /// </summary>
    /// <remarks>
    /// 没有改动时返回原文本的同一实例
    /// </remarks>
    /// <param name="file">正在改写的文件</param>
    /// <param name="text">当前文本，已含前面规则的改动</param>
    /// <param name="session">本次迁移的共享状态，改动与标记记在这里</param>
    /// <returns>改写后的文本；没有改动时为 <paramref name="text"/> 本身</returns>
    public abstract string Apply(MigrationFile file, string text, MigrationSession session);
}
