import { existsSync, readFileSync } from "node:fs";
import { createRequire } from "node:module";
import type { DefaultTheme } from "vitepress";
import { defineXiHanConfig } from "@xihanfun/vitepress-theme/config";

// 导航末项显示的版本号取自本站 package.json，发版时只改那一处
const { version } = createRequire(import.meta.url)("../package.json");

const title: string = "曦寒开发框架文档";
const description: string = "基于 .NET 的微内核开发框架，业务写一次，同时发布为 HTTP、gRPC、MCP 和命令行接口";
const keywords: string =
  "曦寒,曦寒懿,开发框架,DotNet,微内核,能力图谱,操作契约,官方文档,开源,XiHanFun,XiHan.Framework";

/** 一章：侧栏里的一个可折叠分组 */
interface Chapter {
  /** 章名，不带编号 */
  text: string;
  /** 本章的页：[标题, 路径]，路径相对 docs/、不带扩展名，按阅读顺序排列 */
  pages: [text: string, path: string][];
}

// 教程目录：每章是一个分组，不放单篇文章。页面 H1 与条目标题一致；章与页的编号只由下面的数组顺序生成，
// 标题与条目文本里都不手写编号，调整顺序只改这里
const chapters: Chapter[] = [
  {
    text: "关于曦寒",
    pages: [
      ["介绍", "appendix/introduction"],
      ["框架定位", "appendix/positioning"],
      ["为什么是曦寒", "appendix/why"],
      ["设计哲学", "appendix/philosophy"],
    ],
  },
  {
    text: "入门指南",
    pages: [
      ["环境与安装", "getting-started/installation"],
      ["第一个应用", "getting-started/first-app"],
      ["核心概念", "getting-started/concepts"],
      ["组合包与选包", "getting-started/profiles"],
      ["项目结构建议", "getting-started/project-structure"],
      ["示例说明", "appendix/samples"],
    ],
  },
  {
    text: "基础概念",
    pages: [
      ["概念总览", "concepts/index"],
      [".NET 与 ASP.NET Core", "concepts/dotnet"],
      ["HTTP", "concepts/http"],
      ["REST 与 OpenAPI", "concepts/rest-openapi"],
      ["gRPC", "concepts/grpc"],
      ["MCP", "concepts/mcp"],
      ["CloudEvents 与 Webhook", "concepts/cloudevents-webhooks"],
      ["依赖注入与控制反转", "concepts/dependency-injection"],
      ["模块化", "concepts/modularity"],
      ["微内核", "concepts/microkernel"],
      ["管道与中间件", "concepts/middleware"],
      ["面向切面编程", "concepts/aop"],
      ["渐进式框架", "concepts/progressive"],
      ["动态 API", "concepts/dynamic-api"],
      ["领域驱动设计", "concepts/ddd"],
      ["CQRS", "concepts/cqrs"],
      ["事件驱动", "concepts/event-driven"],
      ["缓存", "concepts/caching"],
      ["消息队列", "concepts/message-queue"],
      ["分布式锁", "concepts/distributed-lock"],
      ["可观测性", "concepts/observability"],
      ["多租户", "concepts/multi-tenancy"],
      ["语言中立规范与多语言 SDK", "concepts/language-neutral"],
    ],
  },
  {
    text: "应用启动",
    pages: [
      ["装配入口", "startup/bootstrap"],
      ["特性与清单", "startup/features"],
      ["能力图谱与 Provider", "startup/capabilities"],
      ["生命周期与健康", "startup/lifecycle"],
      ["依赖注入", "startup/dependency-injection"],
      ["执行管道", "startup/pipeline"],
      ["调用上下文", "startup/invocation-context"],
    ],
  },
  {
    text: "配置与选项",
    pages: [
      ["配置模型与选项", "configuration/options"],
      ["配置目录与热更新", "configuration/config-directory"],
      ["资源绑定", "configuration/bindings"],
      ["远程配置与密钥", "configuration/remote"],
    ],
  },
  {
    text: "Web 应用开发",
    pages: [
      ["ASP.NET Core 宿主", "web/hosting"],
      ["操作契约", "web/operations"],
      ["HTTP 路由与载荷", "web/routing"],
      ["端点里使用框架", "web/endpoints"],
      ["实时通信", "web/realtime"],
      ["规范化接口文档（OpenAPI）", "web/openapi"],
      ["结果与错误处理", "web/errors"],
      ["数据校验", "web/validation"],
    ],
  },
  {
    text: "数据库操作指南",
    pages: [
      ["领域模型", "persistence/domain"],
      ["持久化与 Provider", "persistence/overview"],
      ["仓储读写", "persistence/repositories"],
      ["工作单元与事务", "persistence/unit-of-work"],
      ["EF Core Provider", "persistence/entity-framework-core"],
      ["SqlSugar Provider", "persistence/sqlsugar"],
      ["建表约定与索引", "persistence/schema"],
      ["连接与运行时数据源", "persistence/connections"],
      ["标识生成", "persistence/identifiers"],
    ],
  },
  {
    text: "SaaS 多租户",
    pages: [
      ["租户解析与隔离", "multi-tenancy/resolution"],
      ["租户分片与分库", "multi-tenancy/sharding"],
      ["数据库租户目录", "multi-tenancy/database"],
    ],
  },
  {
    text: "安全鉴权",
    pages: [
      ["认证", "security/authentication"],
      ["授权与权限", "security/authorization"],
      ["RBAC 授予与条件", "security/grants"],
      ["通行密钥", "security/webauthn"],
      ["IP 归属地", "security/ip-region"],
      ["出站地址策略", "security/outbound"],
    ],
  },
  {
    text: "分布式缓存",
    pages: [
      ["缓存读写", "caching/basics"],
      ["分布式锁与幂等", "caching/locks"],
      ["分区限流", "caching/rate-limiting"],
      ["两级缓存与键管理", "caching/hybrid"],
    ],
  },
  {
    text: "消息与事件",
    pages: [
      ["发布与订阅", "messaging/pubsub"],
      ["领域事件与发件箱", "messaging/domain-events"],
      ["延迟投递", "messaging/delayed"],
      ["队列与流", "messaging/streams"],
    ],
  },
  {
    text: "多协议暴露",
    pages: [
      ["gRPC", "protocols/grpc"],
      ["MCP", "protocols/mcp"],
      ["CloudEvents", "protocols/cloudevents"],
      ["入站 Webhook", "protocols/webhooks"],
      ["命令行宿主", "protocols/command-line"],
    ],
  },
  {
    text: "定时任务",
    pages: [
      ["作业与计划", "scheduling/jobs"],
      ["集群与管理", "scheduling/cluster"],
    ],
  },
  {
    text: "工作流",
    pages: [
      ["定义与发布", "workflow/definitions"],
      ["实例与用户任务", "workflow/instances"],
      ["活动与扩展", "workflow/activities"],
    ],
  },
  {
    text: "对象存储",
    pages: [
      ["读写与列举", "object-storage/basics"],
      ["分片、预签名与命名实例", "object-storage/advanced"],
    ],
  },
  {
    text: "通用能力",
    pages: [
      ["全球化和本地化", "common/localization"],
      ["审计", "common/auditing"],
      ["日志与可观测性", "common/observability"],
      ["弹性与限流", "common/resilience"],
      ["JSON 序列化与 Native AOT", "common/serialization"],
    ],
  },
  {
    text: "AI",
    pages: [
      ["模型与对话", "ai/chat"],
      ["工具与知识库", "ai/tools"],
    ],
  },
  {
    text: "插件",
    pages: [
      ["隔离级别与清单", "plugins/overview"],
      ["进程外插件", "plugins/out-of-process"],
      ["Wasm 插件", "plugins/wasm"],
    ],
  },
  {
    text: "规范与多语言 SDK",
    pages: [
      ["规范与多语言", "appendix/spec"],
      ["Go SDK", "sdks/go"],
      ["TypeScript SDK", "sdks/typescript"],
      ["Rust SDK", "sdks/rust"],
      ["Java SDK", "sdks/java"],
      ["Python SDK", "sdks/python"],
      ["PHP SDK", "sdks/php"],
    ],
  },
  {
    text: "托管、部署、发布",
    pages: [
      ["应用清单与 xihan pack", "deployment/pack"],
      ["Kubernetes", "deployment/kubernetes"],
    ],
  },
  {
    text: "测试指南",
    pages: [
      ["单元与集成测试", "testing/basics"],
      ["一致性套件与门禁", "testing/conformance"],
    ],
  },
  {
    text: "扩展与二次开发",
    pages: [
      ["写一个 Provider", "extending/provider"],
      ["能力包与中间件", "extending/feature"],
    ],
  },
  {
    text: "AI 辅助开发",
    pages: [
      ["For Agents", "agents/agents"],
      ["MCP Server", "agents/mcp"],
      ["xihan 工具", "agents/cli"],
      ["LLMs.txt", "agents/llms"],
    ],
  },
  {
    text: "附录",
    pages: [
      ["常见问题", "appendix/faq"],
      ["路线图", "appendix/roadmap"],
      ["发展大事记", "appendix/milestones"],
      ["贡献指南", "appendix/contributing"],
      ["支持曦寒", "appendix/support"],
    ],
  },
];

/** 页面路径转成站内链接：目录首页 index 落到目录本身 */
function pageLink(path: string): string {
  return `/${path.replace(/(^|\/)index$/, "$1")}`;
}

// 章与页的编号按数组下标生成：章「1. 章名」，页「1.1 页名」
function chapterItem(chapter: Chapter, index: number): DefaultTheme.SidebarItem {
  const no = index + 1;
  return {
    text: `${no}. ${chapter.text}`,
    collapsed: true,
    items: chapter.pages.map(([text, path], page) => ({ text: `${no}.${page + 1} ${text}`, link: pageLink(path) })),
  };
}

/** 包参考的一组：同一领域先列抽象包，再列默认实现与 Provider */
interface PackageGroup {
  /** 组名，不带编号 */
  text: string;
  /** 本组的包：[侧栏标题, 页名]，页面在 docs/packages/ 下 */
  packages: [text: string, name: string][];
}

// 包参考目录：编号同样只由数组顺序生成；环层写在各包页的信息表里
const packageGroups: PackageGroup[] = [
  {
    text: "原语与内核",
    packages: [
      ["Primitives", "primitives"],
      ["Kernel", "kernel"],
      ["Kernel.Generators", "kernel-generators"],
      ["Kernel.Analyzers", "kernel-analyzers"],
    ],
  },
  {
    text: "领域与持久化",
    packages: [
      ["Domain", "domain"],
      ["Persistence.Abstractions", "persistence-abstractions"],
      ["Persistence.InMemory", "persistence-inmemory"],
      ["Persistence.EntityFrameworkCore", "persistence-entityframeworkcore"],
      ["Persistence.SqlSugar", "persistence-sqlsugar"],
      ["Persistence.Generators", "persistence-generators"],
    ],
  },
  {
    text: "多租户 · 安全",
    packages: [
      ["MultiTenancy.Abstractions", "multitenancy-abstractions"],
      ["MultiTenancy.InMemory", "multitenancy-inmemory"],
      ["MultiTenancy.Database", "multitenancy-database"],
      ["Security.Abstractions", "security-abstractions"],
      ["Security.InMemory", "security-inmemory"],
      ["Security.Database", "security-database"],
      ["Security.Jwt", "security-jwt"],
      ["Security.OpenIdConnect", "security-openidconnect"],
      ["Security.Ip2Region", "security-ip2region"],
      ["Security.WebAuthn", "security-webauthn"],
    ],
  },
  {
    text: "缓存 · 消息",
    packages: [
      ["Caching.Abstractions", "caching-abstractions"],
      ["Caching.InMemory", "caching-inmemory"],
      ["Caching.Redis", "caching-redis"],
      ["Caching.Hybrid", "caching-hybrid"],
      ["Caching.Remote", "caching-remote"],
      ["Messaging.Abstractions", "messaging-abstractions"],
      ["Messaging.InMemory", "messaging-inmemory"],
      ["Messaging.RabbitMQ", "messaging-rabbitmq"],
      ["Messaging.Kafka", "messaging-kafka"],
      ["Messaging.Redis", "messaging-redis"],
    ],
  },
  {
    text: "调度 · 工作流",
    packages: [
      ["Scheduling.Abstractions", "scheduling-abstractions"],
      ["Scheduling.InMemory", "scheduling-inmemory"],
      ["Scheduling.Database", "scheduling-database"],
      ["Scheduling.Kubernetes", "scheduling-kubernetes"],
      ["Workflow.Abstractions", "workflow-abstractions"],
      ["Workflow.InMemory", "workflow-inmemory"],
      ["Workflow.Database", "workflow-database"],
    ],
  },
  {
    text: "本地化 · 存储 · 配置",
    packages: [
      ["Localization.Abstractions", "localization-abstractions"],
      ["Localization.InMemory", "localization-inmemory"],
      ["Localization.Database", "localization-database"],
      ["ObjectStorage.Abstractions", "objectstorage-abstractions"],
      ["ObjectStorage.FileSystem", "objectstorage-filesystem"],
      ["ObjectStorage.S3", "objectstorage-s3"],
      ["Configuration.Abstractions", "configuration-abstractions"],
      ["Configuration.Nacos", "configuration-nacos"],
    ],
  },
  {
    text: "审计 · 可观测性 · AI",
    packages: [
      ["Auditing.Abstractions", "auditing-abstractions"],
      ["Auditing.InMemory", "auditing-inmemory"],
      ["Auditing.Database", "auditing-database"],
      ["Observability.Abstractions", "observability-abstractions"],
      ["Observability.Host", "observability-host"],
      ["Observability.OpenTelemetry", "observability-opentelemetry"],
      ["AI.Abstractions", "ai-abstractions"],
      ["AI.OpenAI", "ai-openai"],
      ["AI.Mcp", "ai-mcp"],
      ["AI.VectorData", "ai-vectordata"],
    ],
  },
  {
    text: "宿主与协议",
    packages: [
      ["Hosting.AspNetCore", "hosting-aspnetcore"],
      ["Hosting.CommandLine", "hosting-commandline"],
      ["Protocols.Http", "protocols-http"],
      ["Protocols.Grpc", "protocols-grpc"],
      ["Protocols.Mcp", "protocols-mcp"],
      ["Protocols.CloudEvents", "protocols-cloudevents"],
      ["Protocols.Webhooks", "protocols-webhooks"],
    ],
  },
  {
    text: "插件",
    packages: [
      ["Plugins.Protocol", "plugins-protocol"],
      ["Plugins.InProcess", "plugins-inprocess"],
      ["Plugins.OutOfProcess", "plugins-outofprocess"],
      ["Plugins.Wasm", "plugins-wasm"],
    ],
  },
  {
    text: "组合包与工具链",
    packages: [
      ["Profiles.Minimal", "profiles-minimal"],
      ["Profiles.Standard", "profiles-standard"],
      ["Profiles.Full", "profiles-full"],
      ["Cli", "cli"],
      ["Testing", "testing"],
      ["Conformance", "conformance"],
    ],
  },
];

const packagesGroup: DefaultTheme.SidebarItem = {
  text: "包参考",
  link: "/packages/",
  items: packageGroups.map((group, index) => {
    const no = index + 1;
    return {
      text: `${no}. ${group.text}`,
      collapsed: true,
      items: group.packages.map(([text, name], page) => ({ text: `${no}.${page + 1} ${text}`, link: `/packages/${name}` })),
    };
  }),
};

// 侧栏按路径分开：/packages/ 下只显示包参考（顶部导航「包」进入），其余页面显示教程章节；
// VitePress 按路径深度优先匹配，/packages/ 先于 / 生效；首页是 layout: home，不落侧栏
const sidebar: DefaultTheme.Sidebar = {
  "/packages/": [packagesGroup],
  "/": chapters.map(chapterItem),
};

const nav: DefaultTheme.NavItem[] = [
  {
    text: "指南",
    activeMatch: "^/(?!packages/|changelog)",
    items: [
      {
        text: "开始",
        items: [
          { text: "介绍", link: "/appendix/introduction" },
          { text: "环境与安装", link: "/getting-started/installation" },
          { text: "第一个应用", link: "/getting-started/first-app" },
          { text: "核心概念", link: "/getting-started/concepts" },
          { text: "基础概念", link: "/concepts/" },
        ],
      },
      {
        text: "深入",
        items: [
          { text: "应用启动", link: "/startup/bootstrap" },
          { text: "Web 应用开发", link: "/web/hosting" },
          { text: "数据库操作指南", link: "/persistence/domain" },
          { text: "安全鉴权", link: "/security/authentication" },
          { text: "插件", link: "/plugins/overview" },
          { text: "常见问题", link: "/appendix/faq" },
        ],
      },
      {
        text: "AI 辅助开发",
        items: [
          { text: "For Agents", link: "/agents/agents" },
          { text: "MCP Server", link: "/agents/mcp" },
          { text: "xihan 工具", link: "/agents/cli" },
        ],
      },
    ],
  },
  { text: "包", link: "/packages/", activeMatch: "/packages/" },
  {
    text: "生态",
    items: [
      {
        text: "官方生态",
        items: [
          { text: "社区官网", link: "https://www.xihanfun.com" },
          { text: "开发框架", link: "/" },
          { text: "视图组件", link: "https://ui.docs.xihanfun.com" },
          { text: "基础应用", link: "https://basicapp.docs.xihanfun.com" },
        ],
      },
      {
        text: "规范与 SDK",
        items: [
          { text: "XiHan Spec", link: "/appendix/spec" },
          { text: "Go SDK", link: "/sdks/go" },
          { text: "TypeScript SDK", link: "/sdks/typescript" },
          { text: "Rust SDK", link: "/sdks/rust" },
          { text: "Java SDK", link: "/sdks/java" },
          { text: "Python SDK", link: "/sdks/python" },
          { text: "PHP SDK", link: "/sdks/php" },
        ],
      },
      {
        text: "设计器",
        items: [
          { text: "打印设计器", link: "https://print.docs.xihanfun.com" },
          { text: "流程设计器", link: "https://flow.docs.xihanfun.com" },
          { text: "表单设计器", link: "https://form.docs.xihanfun.com" },
          { text: "报表设计器", link: "https://report.docs.xihanfun.com" },
        ],
      },
    ],
  },
  {
    text: "支持",
    items: [
      { text: "公约", link: "https://docs.xihanfun.com/cosmos/code-of-conduct" },
      { text: "参与", link: "https://docs.xihanfun.com/cosmos/contributing" },
      { text: "赞助", link: "https://docs.xihanfun.com/cosmos/sponsor" },
    ],
  },
  {
    text: `v${version}`,
    items: [
      { text: "更新日志", link: "/changelog" },
      { text: "NuGet", link: "https://www.nuget.org/profiles/XiHanFun" },
      { text: "旧版文档", link: "https://github.com/XiHanFun/XiHan.Framework/tree/release/v4/docs" },
    ],
  },
];

// 机读正文里没有图，把 <XxxDiagram /> 换成图注；图注取自图组件 XdFigure 的 caption
const diagramDir = new URL("./theme/diagrams/", import.meta.url);
function diagramCaption(name: string): string | undefined {
  const file = new URL(`${name}.vue`, diagramDir);
  if (!existsSync(file)) {
    return undefined;
  }
  return /<XdFigure[^>]*\scaption="([^"]+)"/.exec(readFileSync(file, "utf8"))?.[1];
}

// llms.txt 的栏目按顶层目录登记、按首次出现在目录里的顺序排列；一个目录分在几章时取第一章的章名，
// appendix 既有开头的「关于曦寒」也有末尾的「附录」，单独起名；根目录只有首页与更新日志
const guideDirs = [...new Set(chapters.flatMap((chapter) => chapter.pages.map(([, path]) => path.split("/")[0])))];
const dirLabels: Record<string, string> = { appendix: "关于曦寒与附录" };
const llmsSections = [
  { dir: ".", label: "首页与更新日志" },
  ...guideDirs.map((dir) => ({
    dir,
    label: dirLabels[dir] ?? chapters.find((chapter) => chapter.pages.some(([, path]) => path.startsWith(`${dir}/`)))!.text,
  })),
  { dir: "packages", label: "包参考" },
];

export default defineXiHanConfig({
  title,
  description,
  keywords,
  repo: "XiHan.Framework",
  // 构建时产出 sitemap.xml 供搜索引擎发现全部页面；地址与 package.json 的 homepage 一致，public/robots.txt 指向它
  sitemap: { hostname: "https://framework.docs.xihanfun.com" },
  banner: {
    id: "2026-12-framework-5-0",
    text: "XiHan Framework 5.0 正式版已发布",
    link: "/changelog",
    linkText: "查看更新日志",
  },
  llms: {
    title: "曦寒开发框架",
    summary:
      "XiHan Framework 是一套语言中立的应用框架规范（XiHan Spec）及其 .NET 10 参考实现：原语层与微内核之上，子系统以抽象包、零外部依赖的默认实现与可替换的 Provider 组成；特性在清单里按能力 ID 声明依赖，内核求解能力图谱后显式装配；每次调用经过固定十一个阶段的管道；一份操作契约同时经 HTTP、gRPC、MCP 与命令行暴露。",
    sections: llmsSections,
    transform: (body) =>
      body.replace(/^[ \t]*<([A-Z]\w*Diagram)\s*\/>[ \t]*$/gm, (_tag, name: string) => {
        const caption = diagramCaption(name);
        return caption ? `> 图：${caption}` : "";
      }),
    bundles: [
      { name: "guide", label: "教程", dirs: guideDirs },
      { name: "packages", label: "包参考", dirs: ["packages"] },
    ],
  },
  themeConfig: {
    // 左上角显示的项目名；浏览器标签与搜索结果用上面的 title
    siteTitle: "XiHan.Framework",
    nav,
    sidebar,
    // 文档在 dev 分支的 docs/ 下，主题按 main 分支 docs/ 推出的编辑链接不适用
    editLink: {
      text: "在 GitHub 上编辑此页",
      pattern: "https://github.com/XiHanFun/XiHan.Framework/tree/dev/docs/:path",
    },
  },
});
