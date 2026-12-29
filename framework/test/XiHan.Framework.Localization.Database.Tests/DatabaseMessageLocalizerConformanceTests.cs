// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Localization.Conformance;

namespace XiHan.Framework.Localization.Database.Tests;

/// <summary>
/// 没有数据库翻译时
/// </summary>
/// <remarks>
/// <see cref="DatabaseMessageLocalizer"/> 跑完整套 <see cref="MessageLocalizerConformance"/> 用例
/// </remarks>
public sealed class DatabaseMessageLocalizerConformanceTests : MessageLocalizerConformance
{
    /// <inheritdoc />
    protected override IMessageLocalizer CreateLocalizer(IEnumerable<MessageCatalog> catalogs, LocalizationOptions options) => new DatabaseMessageLocalizer(catalogs, options);
}
