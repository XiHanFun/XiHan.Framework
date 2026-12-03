# ADR-0377 `xihan setup --dry-run` 遇到读不了的配置照样打印片段

## 状态

已采纳。改动范围：
- `Cli`：`SetupCommand` 读配置与输出的顺序。
- 文档站：MCP Server 页「用 setup 一步配好」与常见问题，Cli 包页 `--dry-run` 一行与错误码表。

规范、公开面、错误码、消息键、配置键都不变，也没有新增文案。

## 日期

2026-12-03

## 背景

`xihan setup` 要合并的客户端配置（`.mcp.json`、`.cursor/mcp.json`、`.vscode/mcp.json`）读不了时，以 `CLI_VALIDATION_006` 失败，一个文件都不写。失败文案的最后一句是「请按 --dry-run 打印的片段手动合并」。

可是带上 `--dry-run` 再运行，得到的是同一个 `CLI_VALIDATION_006`，片段打印不出来。用户照着提示做，又回到原地。

## 查明的事实

- **失败从哪来**：`SetupCommand.ExecuteAsync` 在看 `--dry-run` 之前，先用 `SetupPlanner.ReadConfig` 把全部 JSON 配置读一遍，任何一份读不了就写失败、返回 2。这样排是为了「一个文件都不写」（ADR-0076）：不留下改了一半的项目。试运行本来就不写文件，这道检查对它没有意义，却挡住了它。
- **读不了的三种情形**：带注释的 JSONC、顶层不是对象（`cli.setup.config_not_object`）、不是合法 UTF-8（ADR-0312，`cli.setup.config_invalid`，`reason` 为 `the file is not valid UTF-8`）。两条文案的 10 种语言都以「按 --dry-run 打印的片段手工合并」结尾。
- **片段与现有文件无关**：`SetupPlanner.Snippet` 只由动作算出 `{ 服务表: { "xihan-framework": 配置 } }`，不读现有文件，读不了也算得出来。
- **文档把它写成了限制**：MCP Server 页写着「这个检查在 `--dry-run` 之前，所以这时 `--dry-run` 也会失败」。
- **规范**：RFC-0016「工具链」写的是 `--dry-run` 只输出要写的内容，以及配置不是合法 JSON 对象时一个文件都不写、`CLI_VALIDATION_006`。没有要求试运行也失败。
- **已有的输出约定**：
  - 不改变结果的提示写 stderr，一行面向人的句子，stdout 与退出码不变：`xihan mcp` 的版本不一致提示（RFC-0016），命令行宿主的弃用提示（`protocol/commandline.md`）。
  - 让用户手工放进配置的片段，标题用 `cli.setup.print`（「把下面这段加进 {path}：」），Codex 的用户级配置就是这样给的。
  - 在非失败的输出里描述配置读不了，用读配置失败的那条 `Error` 的文案：`--check` 的未就绪清单就是这样做的。
  - 失败才在 stderr 写一行 JSON 并以非零退出，脚本只在非零退出时解析 stderr 的最后一行。
- **复现**：新用例 `SetupCommandTests.Setup_DryRun_WithAnUnreadableConfig_PrintsTheSnippetAndTheProblem_WithoutWriting`（JSONC 与顶层是数组两种数据）在改动前都失败，退出码 2。

## 备选

1. **试运行不失败：stderr 写一行与失败时 `detail` 相同的说明，stdout 以 `cli.setup.print` 给出片段，退出码 0**：采纳。三件事都按已有约定：
   - 不改变结果的提示写 stderr。
   - 手工合并的片段用 `cli.setup.print` 作标题。
   - 读不了的原因用失败本身的文案。
   失败文案说的「按 --dry-run 打印的片段手工合并」，现在就是紧接着打印的那一段。
2. **打印片段之后仍报 `CLI_VALIDATION_006`、退出码 2**：否决。试运行已经做完了要它做的事（给出要写的内容）。失败 JSON 加非零退出会让调用方当成失败，用户照文档走「看片段、手工合并」这条路，每次都看到一个错误。要在 CI 里卡住未就绪的配置，用的是 `--check`。
3. **为试运行的提示新加消息键**（比如写明「不带 --dry-run 会失败」）：否决。现有失败文案已经说清了是哪个文件、为什么读不了、没有改动文件、要手工合并。新句子要带上原因，就得照「带 reason」与「顶层不是对象」两种情形各加一个键，每个键 10 种语言。沿用同一句，用户在试运行里看到的，就是真正执行时 `detail` 会报的那一句。
4. **stdout 标题照旧写「将在 … 里写入 'xihan-framework'」**：否决。真正执行时不会写这个文件，这句话是错的。
5. **提示也写 stdout**：否决。试运行的 stdout 是要写或要合并的内容，提示按约定写 stderr；`> plan.txt` 时文件里只有内容。
6. **让 setup 读得了 JSONC，带注释合并后写回**：不在这次范围。写回会丢掉用户的注释，ADR-0076 有意不碰 JSONC。

## 决策

1. **不带 `--dry-run` 不变**：遇到第一份读不了的配置即以 `CLI_VALIDATION_006` 失败，退出码 2，一个文件都不写。`--check` 也不变。
2. **带 `--dry-run` 时**，仍先把全部 JSON 配置读一遍，读不了的记下来、不失败。然后按规划的顺序逐项输出：
   - 读不了的 JSON 配置：stderr 写一行，是这次读配置失败的 `Error` 按 `--locale` 渲染的文案，与真正执行时失败 JSON 里的 `detail` 相同。stdout 先写 `cli.setup.print` 的标题，再写这一项的片段。
   - 其余动作照旧：「将在 … 里写入 …」加片段、「将写入 <技能文件>。」、Codex 的片段。
   - 退出码 0，不写任何文件。
3. **规范不改**：RFC-0016 的「`--dry-run` 只输出要写的内容」已经覆盖这一行为。

## 影响

- **使用者**：配置是 JSONC 或写坏了时，`--dry-run` 给出要合并的片段，失败文案指的路走得通。
- **脚本**：同样的输入，`setup --dry-run` 的退出码由 2 变为 0。判断配置是否就绪照旧用 `--check`。
- **公开面**：没有变化。错误码、消息键与 10 种语言文件都不变。
- **文档站**：
  - MCP Server 页「读不了就不写」一条与常见问题「setup 报 CLI_VALIDATION_006」改为试运行照样给出片段。
  - Cli 包页 `--dry-run` 一行与错误码表写明试运行不报这个错。
- **验证**（本机 Windows，Release）：
  - 新用例改动前两组数据都失败，改动后通过。用例同时核对 stderr 那一行等于不带 `--dry-run` 时失败 JSON 的 `detail`，以及两次运行后配置文件的内容与技能目录都没有变化。
  - CLI 与测试项目零警告构建，CLI 测试项目与架构测试全部通过。
  - 用构建出的工具对一个带注释的 `.vscode/mcp.json` 执行：试运行退出码 0，stderr 一行说明，stdout 给出片段；不带 `--dry-run` 时 `CLI_VALIDATION_006`、退出码 2，文件不变。

## 没有解决的

- **JSONC 仍然读不了**：手工合并后文件仍带注释时，`setup` 依旧以 `CLI_VALIDATION_006` 失败，`--check` 也一直把这个文件列为未就绪。技能文件要用 `--mode skill` 单独写入，文档的常见问题已写明。
- **技能那一行**：试运行里技能文件仍列为「将写入」，而真正执行时会先停在读不了的配置上、一个文件都不写。stderr 那一行就是真正执行时的失败文案，没有再加一行汇总。
- **规范的字面**：RFC-0016 没有逐字写出试运行遇到读不了的配置怎样输出。规范这次只读，下次修订「工具链」一节时可以补一句。
