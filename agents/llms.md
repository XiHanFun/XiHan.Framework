来源：https://framework.docs.xihanfun.com/agents/llms

# LLMs.txt

文档站在构建时产出一组给大语言模型读的纯文本资产，内容与站点正文同源；本页列出这些资产的内容与格式，以及在 AI 编程工具里怎样按需取用。

## 概念

`llms.txt` 是一种给大语言模型读的站点索引约定：站点根目录放一个 Markdown 文件，列出站点有哪些页面、每页讲什么、去哪里取纯文本。模型先读索引，再只取需要的页面，比抓取 HTML 省上下文，也不会把导航、脚本当成正文。本站按这个约定，在每次构建时从同一批 Markdown 源文件现算出下列资产：

> 图：文档站构建时从同一批 Markdown 源文件现算出机读资产：先把只给页面看的写法压平，再写出每页 .md、索引、全站正文与两个分册

| 资产 | 什么时候用 |
| --- | --- |
| `/llms.txt` | 第一次接触框架、不知道该读哪页时，先读它 |
| 单页 `.md` | 已经知道要读哪页，只取这一页 |
| `/llms-guide.txt` | 一次读完全部教程章节，适合上下文窗口很大的工具 |
| `/llms-packages.txt` | 一次读完全部包参考页 |
| `/llms-full.txt` | 全站正文，体积最大，通常不需要 |

这些资产讲的是「文档站当前的内容」。要让 AI 编程工具严格按项目所用的框架版本查证，配上知识库 MCP 服务 `xihan mcp`：它把同版本的文档全文嵌在工具里，见 [MCP Server](/agents/mcp)。

## 快速开始

先读索引，再取需要的页：

```bash
curl -s https://framework.docs.xihanfun.com/llms.txt
curl -s https://framework.docs.xihanfun.com/getting-started/first-app.md
```

在编码助手里，把下面这句写进项目说明文件，让它自己按需取：

```text
这个项目的后端用 XiHan Framework。写代码前读 https://framework.docs.xihanfun.com/llms.txt，按需取其中列出的页面（页面地址后加 .md 得到 Markdown）。
```

完整的提示词见 [For Agents](/agents/agents#复制这段提示词)。

## 详细用法

### 资产与格式

下表的路径相对站点根地址 `https://framework.docs.xihanfun.com`：

| 文件 | 内容 |
| --- | --- |
| `/llms.txt` | 索引：站点标题、一段框架简介、「机读资产」列表（其余资产的地址与页数，以及单页 `.md` 的取法），然后按栏目列出每页 `- [标题](地址): 一句话摘要` |
| `/llms-full.txt` | 全站正文：开头一段说明页数与索引地址，之后每页一块，以 `---` 分隔 |
| `/llms-guide.txt` | 「教程」分册：侧栏全部章节（从「关于曦寒」到「附录」）的页面，格式同上 |
| `/llms-packages.txt` | 「包参考」分册：包总览与全部包页 |
| `/<页面路径>.md` | 单页，如 `/agents/mcp.md`；首页是 `/index.md` |

每一页的纯文本块（单页 `.md` 与分册里的每一块相同）以一行 `来源：<页面地址>` 开头，空一行后是这页的 Markdown；正文没有一级标题时补上标题。每页正文上方的「取本页 Markdown」链接就指向这一页的 `.md`。

### 栏目与摘要

`llms.txt` 的栏目按侧栏顺序排列：

- 「首页与更新日志」：站点根目录的页面；
- 侧栏各章：按目录归入它第一次出现的那一章，`appendix` 目录单独叫「关于曦寒与附录」；
- 「包参考」：`packages` 目录。

栏目内的页面按路径排序。每页的摘要取一级标题后的第一段正文，压成一行，截到第一个句号（句号在 200 字以内时），否则截取前 160 字；以标题、表格、提示块、图片或 HTML 标签开头的段落不当作摘要。

### 正文怎样压平

机读正文不需要页面组件，构建时做这些转换，围栏代码块里的示例原样保留：

| 页面里的写法 | 机读正文里 |
| --- | --- |
| 单独占一行的图组件，如 `<ToolLlmsAssetsDiagram />` | `> 图：<图注>`，图注取自图组件的 `caption` |
| ``…`` | 行内代码 |
| 徽章 ``…`` | 行内代码 |
| `[[toc]]` | 删除 |

其余 VitePress 写法（如 `::: tip` 提示块、`::: code-group`）保持原文，模型能直接读懂。

### 本地与开发服务器

- 在 XiHan.Framework 仓库内工作的工具，直接读 `docs/` 下的 Markdown 源文件，不需要网络。
- 文档站开发服务器（`pnpm dev`）上，单页 Markdown 按需生成在 `/__markdown/<页面路径>.md`，与构建产物相同；`llms*.txt` 只在 `pnpm build` 后出现在 `docs/.vitepress/dist/`。

### 在 AI 编程工具中使用

| 工具 | 做法 |
| --- | --- |
| Claude Code | 写进项目的 `CLAUDE.md` |
| Cursor | 写进 `.cursor/rules`，或在对话里用 `@Docs` 添加 `llms.txt` 的地址 |
| Codex | 写进项目的 `AGENTS.md` |
| GitHub Copilot | 写进 `.github/copilot-instructions.md` |
| Windsurf | 写进 `.windsurf/rules` |

## 进阶与大型项目

- **控制上下文**：`llms-full.txt` 包含全部页面，多数场景不必整份加载。先读 `llms.txt`，再按需取单页；只做部署的任务取「托管、部署、发布」相关几页即可。
- **版本一致**：站点随文档部署更新。项目停在某个版本、或团队里有多个服务用不同版本时，用 `xihan mcp` 的 `xihan_framework_search` 检索（传 `page` 读整页），数据与项目引用的版本一致。
- **离线环境**：无法访问外网时，用 `xihan mcp`（工具包可以先下载进内部 NuGet 源），或把框架仓库的 `docs/` 一并放进工作区。

## 扩展

给文档站写页面时，这几条决定机读资产的质量：

- 一级标题下紧跟一句话定位，它就是 `llms.txt` 里这页的摘要。
- 图组件的 `caption` 写成完整的一句话，它就是机读正文里替代图的文字。
- 页面只依赖站点的 Markdown 与已有组件；新的组件写法若不在上面的转换表里，会原样进入机读正文。

## 常见问题

### `llms.txt` 里没有我要的页面

`docs/` 下的每个 Markdown 页面都会出现，不论是否登记在侧栏；但资产在构建时生成，新页面要等站点重新构建并部署后才能看到。在仓库里工作时直接读 `docs/` 下的源文件。

### 单页 `.md` 返回 404

确认地址是页面地址加 `.md`（如 `/packages/kernel.md`），目录首页是 `<目录>/index.md`。开发服务器上的地址是 `/__markdown/<页面路径>.md`。

### 机读正文里图的位置只有一句话

机读正文没有图，图组件按设计换成了图注。需要看图时打开页面本身。

## 延伸阅读

- 站内：[For Agents](/agents/agents)、[MCP Server](/agents/mcp)、[xihan 工具](/agents/cli)
- 外部：[llms.txt 约定](https://llmstxt.org/)
