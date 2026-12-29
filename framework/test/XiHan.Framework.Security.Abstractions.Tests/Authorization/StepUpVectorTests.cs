// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Security.Abstractions.Authorization;
using XiHan.Framework.Testing.Workspace;

namespace XiHan.Framework.Security.Abstractions.Tests.Authorization;

/// <summary>
/// 回放 <c>step-up.json</c> 的判定样例
/// </summary>
/// <remarks>
/// RFC-0008「二次验证」（ADR-0365）：主体是否已认证、<c>auth_time</c> 与 <c>act</c> 声明的原值、现在与有效期到判定结果。质询样例在宿主的测试里回放
/// </remarks>
public sealed class StepUpVectorTests
{
    /// <summary>
    /// 向量文件的内容
    /// </summary>
    private static readonly StepUpVectors _vectors = SpecVectors.Read<StepUpVectors>("security", "step-up.json");

    [Fact]
    public void Evaluations_GiveTheExpectedOutcome()
    {
        Assert.NotEmpty(_vectors.Evaluations);
        foreach (var c in _vectors.Evaluations)
        {
            var principal = c.Authenticated
                ? new Principal("alice", "test")
                {
                    Claims = [.. c.AuthTime.Select(static v => new KeyValuePair<string, string>(StepUpAuthentication.AuthTimeClaim, v)), .. c.Actor.Select(static v => new KeyValuePair<string, string>(StepUpAuthentication.ActorClaim, v))],
                }
                : Principal.Anonymous;

            var result = StepUpAuthentication.Evaluate(principal, c.MaxAge, DateTimeOffset.FromUnixTimeSeconds(c.Now));

            Assert.True(c.Satisfied == result.IsSuccess, c.Name);
            Assert.True(c.Code == result.Error?.Code, c.Name);
            if (c.Code == SecurityErrors.StepUpRequired)
            {
                Assert.True(Equals(c.MaxAge, result.Error!.Details!["maxAge"]), c.Name);
            }
        }
    }

    /// <summary>
    /// 一次判定样例
    /// </summary>
    private sealed record StepUpEvaluation(string Name, bool Authenticated, string[] AuthTime, string[] Actor, long Now, int MaxAge, bool Satisfied = false, string? Code = null);

    /// <summary>
    /// 一条质询样例（这里不回放，只为严格读取认得这个成员）
    /// </summary>
    private sealed record StepUpChallenge(string Name, string Presented, string[] Schemes, int MaxAge, string Challenge);

    /// <summary>
    /// 向量文件
    /// </summary>
    private sealed record StepUpVectors(StepUpEvaluation[] Evaluations, StepUpChallenge[] Challenges);
}
