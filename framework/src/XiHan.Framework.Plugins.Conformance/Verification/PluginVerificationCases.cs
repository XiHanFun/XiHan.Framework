// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

namespace XiHan.Framework.Plugins.Conformance.Verification;

/// <summary>
/// 全部用例，按执行顺序
/// </summary>
/// <remarks>
/// 名字与顺序同 framework-spec 的运行器 <c>xihan-conformance plugin</c>；一致性套件的每个用例方法对应其中一项
/// </remarks>
internal static class PluginVerificationCases
{
    /// <summary>
    /// 用例表
    /// </summary>
    public static IReadOnlyList<PluginVerificationCase> All { get; } =
    [
        new("handshake", static verifier => verifier.HandshakeAsync()),
        new("refusal", static verifier => verifier.RefusalAsync()),
        new("session", static verifier => verifier.SessionAsync()),
        new("lifecycle", static verifier => verifier.LifecycleAsync()),
        new("order", static verifier => verifier.OrderAsync()),
        new("unknown-operation", static verifier => verifier.UnknownOperationAsync()),
        new("declared-operations", static verifier => verifier.DeclaredOperationsAsync()),
        new("unavailable", static verifier => verifier.UnavailableAsync()),
        new("event", static verifier => verifier.EventAsync()),
        new("event-envelope", static verifier => verifier.EventEnvelopeAsync()),
        new("unsubscribed", static verifier => verifier.UnsubscribedAsync()),
        new("stream", static verifier => verifier.StreamAsync()),
        new("configuration", static verifier => verifier.ConfigurationAsync()),
        new("stop-early", static verifier => verifier.StopEarlyAsync()),
        new("stdin", static verifier => verifier.StdinAsync()),
    ];
}
