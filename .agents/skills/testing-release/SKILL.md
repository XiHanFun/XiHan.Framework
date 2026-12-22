---
name: xihan-framework-testing-release
description: 测试、覆盖率、文档构建、NuGet 打包或发布 XiHan.Framework 时使用。适用于 Microsoft.Testing.Platform 命令、CI 门禁和包清单；不负责实现普通功能，发版步骤见 version-release。
---

# XiHan.Framework 测试与发布

先读 `references/testing-and-release.md`，再以当前 `.github/workflows/ci.yml`、`.github/workflows/release.yml`、`framework/Directory.Build.props` 和 `framework/src/Directory.Build.props` 为事实源。

## 标准验证

```bash
dotnet restore framework/XiHan.Framework.slnx
pwsh -File framework/scripts/Test-Project.ps1 <项目> -Class <类名>   # 先跑被改处的测试类
pwsh -File framework/scripts/Test-Project.ps1 <项目>                 # 再跑所在的测试项目，一次一个
dotnet build framework/XiHan.Framework.slnx -c Release --no-restore          # 测试通过后再跑
```

本机跑测试必须分项目，一次只跑一个，跑完一个再跑下一个；绝对禁止全量单测（见 `AGENTS.md`「分项目跑，禁止全量」）。

- 测试由 Microsoft.Testing.Platform 驱动，不改回 VSTest 形式。
- 只跑受影响的测试项目，等结果出来并通过，再跑整个解决方案的构建、打包等门禁；全部测试项目由 CI 分片跑。不删除断言或降低 CI 阈值制造通过。
- 公开 API、默认值、配置和生命周期变化同步 XML 文档、README、示例与文档站。
- 包输出到 `framework/artifacts/packages/`，不手改包或其他生成物。
- NuGet unlist、标签、推送和发布会改变外部状态，只有用户明确要求时执行。

发布前核对 Release 构建、这个提交的 CI 测试结果、版本、包数量、包内容和工作流状态；失败时停止发布并保留诊断证据。
