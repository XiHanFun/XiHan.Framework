来源：https://framework.docs.xihanfun.com/appendix/support

# 支持曦寒

XiHan Framework 与整个曦寒懿生态自发布以来一直采用 MIT 协议：核心能力永久免费，个人与企业都可以使用和商用，开源版本完整可用、不做削弱，已经以 MIT 公开的能力不会再改成收费。这一页说明你可以怎样支持这个项目，以及遇到问题时去哪里。

> 图：框架在生态里的位置：XiHan Spec 是契约，.NET 参考实现与六种语言的 SDK 都按它实现；BasicApp 的后端基于框架，前端基于 XiHan.UI 与四款设计器

## 一个 Star

最简单的支持。仓库在三处托管，三处都配了 Issue 与 Pull Request 模板，在哪一处提都收得到：

| 平台 | 地址 |
| --- | --- |
| GitHub（主库） | [XiHanFun/XiHan.Framework](https://github.com/XiHanFun/XiHan.Framework) |
| Gitee（同步备库） | [XiHanFun/XiHan.Framework](https://gitee.com/XiHanFun/XiHan.Framework) |
| GitCode（同步备库） | [XiHanFun/XiHan.Framework](https://gitcode.com/XiHanFun/XiHan.Framework) |

## 反馈问题

- 缺陷与功能建议：[GitHub Issues](https://github.com/XiHanFun/XiHan.Framework/issues)。提缺陷时附上框架版本、复现步骤、启动日志里打印的能力图谱与管道，以及 Problem Details 里的错误码与 `traceId`。
- 规范问题（原语语义、清单 Schema、协议映射、插件协议）：提到 [framework-spec](https://github.com/XiHanFun/framework-spec)。
- 使用问题：先查[常见问题](/appendix/faq)，多数问题按错误码就能定位。
- 交流群：QQ 群 749791256。

### 报告安全漏洞

不要在公开的 Issue、讨论区或 Pull Request 里报告。用 GitHub 的私密漏洞报告提交：[Report a vulnerability](https://github.com/XiHanFun/XiHan.Framework/security/advisories/new)，报告只有你和维护者看得到，修复与公告在同一个私密草稿里完成。

报告里写清受影响的包与版本、攻击者需要的前提（匿名调用方、某个租户的已认证用户、插件作者等）、复现步骤与观察到的影响。确认是漏洞的，修复随下一个版本发布，严重的单独发补丁版本，发布后公开安全公告并注明受影响版本与修复版本。修复发布之前请不要公开细节。完整的流程、支持的版本线与范围见仓库根目录的 `SECURITY.md`；基于框架的应用（例如 BasicApp）的漏洞到各自的仓库报告。

## 参与贡献

贡献代码、文档、示例与一致性向量都欢迎。流程与规范见[贡献指南](/appendix/contributing)，组织层面的公约见[贡献者公约](https://docs.xihanfun.com/cosmos/code-of-conduct)。

几类特别欢迎的贡献：

| 方向 | 说明 |
| --- | --- |
| Provider | 为某个子系统写一个新的实现并通过一致性套件，见[写一个 Provider](/extending/provider) |
| 语言 SDK | 按 XiHan Spec 实现另一种语言的原语、清单、上下文与插件运行时，见[规范与多语言](/appendix/spec) |
| 文档 | 教程里讲不清的地方、示例跑不通的地方，直接改这一站的 Markdown |
| 一致性向量 | 发现实现之间行为不一致时，把它写成向量提到规范仓库 |

## 赞助

开发框架、视图组件、基础应用、四款设计器和相关文档站都由作者和贡献者长期维护。赞助用于在线预览环境、云服务器、数据库与对象存储、域名与证书、AI 服务与第三方平台费用，以及文档和功能的持续迭代。

赞助方式、等级与赞助榜单见[支持与赞助](https://docs.xihanfun.com/cosmos/sponsor)。按月赞助的企业或团队会在全部文档站的赞助位展示；个人支持者会进入赞助榜单。赞助后请来信告知要展示的名称、留言和链接。

## 生态里的其他项目

| 项目 | 说明 | 文档 |
| --- | --- | --- |
| XiHan.UI | 框架无关的 headless 视图组件库，生态的前端基座 | [ui.docs.xihanfun.com](https://ui.docs.xihanfun.com) |
| XiHan.BasicApp | 基于本框架与 XiHan.UI 的通用管理内核 | [basicapp.docs.xihanfun.com](https://basicapp.docs.xihanfun.com) |
| 打印、流程、表单、报表设计器 | 框架无关的 Web Components 设计器，可嵌入任意前端；流程设计器自带本框架工作流引擎的节点预设 | [打印](https://print.docs.xihanfun.com) · [流程](https://flow.docs.xihanfun.com) · [表单](https://form.docs.xihanfun.com) · [报表](https://report.docs.xihanfun.com) |
| framework-spec | XiHan Spec：RFC、术语表、一致性向量与黑盒运行器 | [GitHub](https://github.com/XiHanFun/framework-spec) |
| framework-sdk-go | Go SDK，用于编写进程外插件与远程 Provider | [GitHub](https://github.com/XiHanFun/framework-sdk-go) |
| framework-sdk-typescript | TypeScript SDK（npm `xihan-framework`），用于编写进程外插件 | [GitHub](https://github.com/XiHanFun/framework-sdk-typescript) |
| framework-sdk-rust | Rust SDK（crate `xihan-framework`），用于编写进程外插件 | [GitHub](https://github.com/XiHanFun/framework-sdk-rust) |
| framework-sdk-java | Java SDK（`com.xihanfun:xihan-framework`），用于编写进程外插件 | [GitHub](https://github.com/XiHanFun/framework-sdk-java) |
| framework-sdk-python | Python SDK（`xihan-framework`），用于编写进程外插件 | [GitHub](https://github.com/XiHanFun/framework-sdk-python) |
| framework-sdk-php | PHP SDK（`xihanfun/xihan-framework`），用于编写进程外插件 | [GitHub](https://github.com/XiHanFun/framework-sdk-php) |

## 下一步

- [更新日志](/changelog)：各版本的使用者可感知变更
- [介绍](/appendix/introduction)：回到开头，看框架的全貌
