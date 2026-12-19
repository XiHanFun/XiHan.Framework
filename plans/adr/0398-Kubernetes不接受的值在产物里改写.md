# ADR-0398 Kubernetes 不接受的值在产物里改写

## 状态

已采纳。改动范围：
- `Cli`：`KustomizeGenerator` 改写绑定的卷名与缺省的 Secret 名（提交 df87dafd9）、标签 `app.kubernetes.io/version`（提交 ce83e6ac5）、ConfigMap 的键（提交 e808ece4b）；取不重复名字的代码提成 `UniqueName`，与 `AspireGenerator` 共用。
- 测试：`Cli.Tests` 的 `PackagerTests` 加 `Kustomize_BindingNamesKubernetesRejects_GetTheirOwnVolumeAndSecretNames`、`Kustomize_LongBindingNames_AreCutToTheLengthKubernetesAccepts`、`Kustomize_RewrittenSecretNames_GiveWayToTheOnesTheManifestSets`、`Kustomize_VersionLabel_IsWhatKubernetesAccepts_AndTheImageKeepsItsTag`、`Kustomize_ConfigFilesKubernetesRejectsAsKeys_GetTheirOwnKey_AndKeepTheirFileName`、`Kustomize_LongConfigFileNames_AreCutToTheLengthKubernetesAccepts` 与 `Kustomize_AConfigFileListedTwice_IsOneKey`。
- 规范：`packaging/app-manifest.md`「映射」与 RFC-0016 写明三种值怎么改写，`CHANGELOG.md` 记一条 MINOR。
- 文档：`deployment/pack.md`、更新日志。

清单的字段、Schema、错误码与命令行参数都不变。

## 日期

2026-12-19

## 背景

`xihan pack` 把清单里的绑定名、镜像标签与配置文件名原样写进 Kustomize 产物。清单对它们的限制比 Kubernetes 宽，有些清单通得过校验，生成的文件却被 `kubectl apply` 拒绝。ADR-0397 处理 Aspire 的资源名时，发现 Kustomize 有同样的问题。

## 查明的事实

- **卷名**是 DNS 标签：最长 63 个字符，以字母或数字结尾。清单的绑定名可以以 `-` 结尾，也没有长度上限。
- **Secret 名**是 DNS 子域名：最长 253 个字符，同样以字母或数字结尾。连续的 `-` 两处都合法，与 Aspire 不同。
- **标签值**最长 63 个字符，首尾是字母或数字。镜像标签最长 128 个字符，可以以 `-`、`.` 结尾或以 `_` 开头；长分支名加完整提交号就会超过 63 个。
- **ConfigMap 的键**只许字母、数字与 `-`、`_`、`.`，最长 253 个字符，不许以 `..` 开头。文件名可以带空格、中文等。
- **文件名决定覆盖次序**：宿主按文件名的序数次序装载挂载目录里的文件，后面的覆盖前面的（RFC-0016）。
- **选择器只用应用名**：`app.kubernetes.io/version` 不参与选择，改它不影响流量。

标签值与 ConfigMap 键的规则用 `kubectl` 离线核对过。

## 备选

1. **在产物里改写不合的值**：采纳。原来就合法的清单，产物不变。
2. **读清单时拒绝**：否决。同一份清单还用来生成 Dockerfile、Compose 与 Aspire，它们处理得了这些值，拒绝会让现在能用的清单失效；绑定名还要与 Provider 读取的名字一致，不能随意改。
3. **卷名与 Secret 名也照 Aspire 合并连续的 `-`**：否决。Kubernetes 接受 `--`，合并会让已经部署的环境换掉 Secret 名。
4. **缺省的 Secret 名也限到 63 个字符，与字段 `secret` 一致**：否决。64～253 个字符的缺省名现在能用，改短同样会换掉已有的 Secret 名。
5. **只改 ConfigMap 的键，不映射回原文件名**：否决。容器里的文件名跟着变，覆盖次序也会变。
6. **总是写出 `items`**：否决。写了 `items` 就只挂列出的键，用 overlay 往 ConfigMap 加的键不再挂载；只在非写不可时才写。

## 决策

1. 卷名 `binding-<绑定名>` 与缺省的 Secret 名 `<应用名>-<绑定名>` 去掉结尾的 `-`，分别截到 63 与 253 个字符。清单写明的 `secret` 不改，挂载目录仍是 `/bindings/<绑定名>`。
2. 标签 `app.kubernetes.io/version` 把不许的字符换成 `-`，截到 63 个字符，首尾的符号去掉，可以为空。镜像引用与 `newTag` 仍是完整的镜像标签。
3. ConfigMap 的键把连续一段不许的字符换成一个 `-`，截到 253 个字符；有键改写过时，Deployment 以 `items` 列出全部文件并映射回原文件名。
4. 能原样用的名字与清单写明的 `secret` 先占住，改写的让开：已被占用时加 `-2`，还重复就加 `-3`，依此类推。按绑定名或文件名的序数次序取名，同一份清单每次生成的内容相同。

## 影响

- **使用方**：重新运行 `xihan pack` 就得到能用的文件。名字改写过的绑定，按 `bindings.example.yaml` 里的名字创建 Secret。
- **版本标签会截短**：末尾是完整提交号的长标签，截短后提交号缺一段，要看完整版本以镜像名为准。
- **键改写过的 ConfigMap**：用 overlay 加键时，要同样加进 Deployment 的 `items` 才会挂载。
- **附带的变化**：同一个配置文件在清单里写了两次时只算一次；Schema 本来就不许重复，以前生成重复的键。
- **规范**：按 RFC-0024 记 MINOR：以前没有规定，受影响的清单本来就部署不了，没有能用的旧形式要兼容（与 ADR-0397 同一判断）。
- **验证**：三次改动都先写了改动前失败的用例，改动后整库测试全部通过；真实命令行生成的文件用 `kubectl kustomize` 渲染过。

## 没有解决的

- 没有在真实的集群上部署过。
- 以 `..` 开头的配置文件名不改写：Kubernetes 的键与挂载路径都不许。宿主也跳过以 `.` 开头的文件，这样的文件写进清单本来就不起作用。
