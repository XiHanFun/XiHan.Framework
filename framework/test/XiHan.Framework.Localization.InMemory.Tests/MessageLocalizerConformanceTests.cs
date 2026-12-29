// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Localization.Conformance;

namespace XiHan.Framework.Localization.InMemory.Tests;

/// <summary>
/// 让 <see cref="InMemoryMessageLocalizer"/> 跑完整套 <see cref="MessageLocalizerConformance"/> 用例
/// </summary>
public sealed class MessageLocalizerConformanceTests : MessageLocalizerConformance
{
    /// <inheritdoc />
    protected override IMessageLocalizer CreateLocalizer(IEnumerable<MessageCatalog> catalogs, LocalizationOptions options) => new InMemoryMessageLocalizer(catalogs, options);
}
