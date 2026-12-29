// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Cli.Knowledge;

/// <summary>
/// 配置节索引文件 <c>configuration.json</c>
/// </summary>
/// <remarks>
/// 逐条整理自各包 Options 类的 <c>FromConfiguration</c>，以及由 Provider 的构造读取的键（<see cref="ConfigKeyEntry.ReadBy"/>，ADR-0302）；测试以记录读取的配置调用它们，核对键、缺省值、必填与取值范围与代码一致
/// </remarks>
internal sealed record ConfigurationDocument
{
    /// <summary>
    /// 全部配置节，按节路径排序
    /// </summary>
    public IReadOnlyList<ConfigSectionEntry> Sections { get; set; } = [];
}
