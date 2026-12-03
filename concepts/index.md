来源：https://framework.docs.xihanfun.com/concepts/

# 概念总览

这一章收录框架赖以成立的通用概念：从 .NET 运行时、HTTP 与各种协议，到依赖注入、微内核、领域驱动设计、缓存与可观测性。读完这一页，你知道这一章有哪些概念、按什么顺序读，以及哪些概念要去另两个文档站找。

## 这一章是什么

XiHan Framework 是一套语言中立的应用框架规范，加上它的 .NET 参考实现（见[框架定位](/appendix/positioning)）。规范与实现里用到的很多词，例如「控制反转」「管道」「幂等」「CloudEvents」，并不是本框架发明的，它们在业界有公认的含义、成熟的做法和各自的代价。这一章把这些词讲清楚，供刚入门的开发者打基础，也供有经验的开发者在选型时查阅。

每个概念页都按同一个顺序回答问题：

| 小节 | 回答什么 |
| --- | --- |
| 概念 | 它是什么、解决什么问题 |
| 优缺点与适用场景 | 带来什么、要付出什么，什么场合适合、什么场合不适合 |
| 怎么取舍 | 几种做法的对比与明确的选择建议 |
| 本框架怎么落地 | 框架用哪个包、哪个类型、哪段配置实现它，链到指南页与包参考页 |
| 延伸阅读 | 站内相关页，以及官方文档与维基百科 |

这一章与入门指南里的[核心概念](/getting-started/concepts)分工不同：那一页是框架自己的词汇表（特性、清单、能力图谱、操作契约），只讲框架里的含义；这一章讲业界通用的概念本身，最后一节才落到框架。

## 概念地图

> 图：本章的概念按所处位置分成五组：调用经协议进入，框架架构决定应用怎样组装与执行，业务与数据、分布式与运维和它并列，全部运行在 .NET 之上；前端与业务应用的概念在另两站

## 怎么读

不必从头读到尾。按自己的情况挑一条路线，遇到不熟的词再跳到对应的页。

### 入门路线

适合刚接触 .NET 或后端框架的读者。读完这几页，再读[第一个应用](/getting-started/first-app)，代码里的每一行你都知道为什么这样写。

1. [.NET 与 ASP.NET Core](/concepts/dotnet)：代码跑在什么上面
2. [HTTP](/concepts/http)：请求与响应、方法与状态码
3. [REST 与 OpenAPI](/concepts/rest-openapi)：接口怎样设计、怎样描述
4. [依赖注入与控制反转](/concepts/dependency-injection)：对象由谁创建、谁来组装
5. [管道与中间件](/concepts/middleware)：一次请求经过哪些处理环节
6. [模块化](/concepts/modularity)：应用怎样拆成可替换的部件
7. [动态 API](/concepts/dynamic-api)：为什么不用手写控制器
8. [缓存](/concepts/caching)与[可观测性](/concepts/observability)：性能与排障的两个基本功

### 进阶路线

适合做架构选型、或想弄清框架设计取舍的读者。

1. [微内核](/concepts/microkernel)、[渐进式框架](/concepts/progressive)、[语言中立规范与多语言 SDK](/concepts/language-neutral)：框架整体为什么长成这样
2. [面向切面编程](/concepts/aop)：横切逻辑放在哪里
3. [领域驱动设计](/concepts/ddd)、[CQRS](/concepts/cqrs)、[事件驱动](/concepts/event-driven)：业务复杂之后怎样组织代码
4. [消息队列](/concepts/message-queue)、[分布式锁](/concepts/distributed-lock)、[多租户](/concepts/multi-tenancy)：多实例与多客户共用一套系统时的问题
5. [gRPC](/concepts/grpc)、[MCP](/concepts/mcp)、[CloudEvents 与 Webhook](/concepts/cloudevents-webhooks)：HTTP 之外的协议各解决什么

### 按问题查

| 想解决的问题 | 先读 |
| --- | --- |
| 对外提供接口，选 REST、gRPC 还是别的 | [HTTP](/concepts/http)、[REST 与 OpenAPI](/concepts/rest-openapi)、[gRPC](/concepts/grpc) |
| 让 AI 编码工具或智能体调用业务 | [MCP](/concepts/mcp) |
| 接收第三方回调、把事件推给别的系统 | [CloudEvents 与 Webhook](/concepts/cloudevents-webhooks)、[事件驱动](/concepts/event-driven) |
| 少写重复的接口代码 | [动态 API](/concepts/dynamic-api) |
| 大应用怎样拆分、怎样替换实现 | [模块化](/concepts/modularity)、[微内核](/concepts/microkernel)、[依赖注入与控制反转](/concepts/dependency-injection) |
| 认证、事务、日志这类逻辑不想散落在业务代码里 | [管道与中间件](/concepts/middleware)、[面向切面编程](/concepts/aop) |
| 读多写少、热点数据扛不住 | [缓存](/concepts/caching)、[CQRS](/concepts/cqrs) |
| 多个实例同时处理同一件事 | [分布式锁](/concepts/distributed-lock)、[消息队列](/concepts/message-queue) |
| 一套系统服务多家客户 | [多租户](/concepts/multi-tenancy) |
| 线上出了问题不知道从哪查 | [可观测性](/concepts/observability) |
| 后端不用 .NET，能不能用这套框架的约定 | [语言中立规范与多语言 SDK](/concepts/language-neutral) |

## 全部概念

### 运行平台

| 概念 | 一句话 |
| --- | --- |
| [.NET 与 ASP.NET Core](/concepts/dotnet) | 运行时、SDK、NuGet、通用主机、Kestrel、中间件与最小 API、源生成器与 Native AOT，以及框架怎样建在它们之上 |

### 协议与接口

| 概念 | 一句话 |
| --- | --- |
| [HTTP](/concepts/http) | 方法、状态码、头、内容协商、幂等与安全方法、Problem Details |
| [REST 与 OpenAPI](/concepts/rest-openapi) | 以资源为中心设计接口，用 OpenAPI 与 JSON Schema 描述它 |
| [gRPC](/concepts/grpc) | 基于 HTTP/2 与 protobuf 的强类型远程调用 |
| [MCP](/concepts/mcp) | 让大模型应用以统一方式调用外部工具与数据的协议 |
| [CloudEvents 与 Webhook](/concepts/cloudevents-webhooks) | 事件的标准信封，以及系统之间用 HTTP 回调推送事件 |
| [动态 API](/concepts/dynamic-api) | 由服务或契约自动生成 HTTP 端点，而不是逐个手写 |

### 框架架构

| 概念 | 一句话 |
| --- | --- |
| [依赖注入与控制反转](/concepts/dependency-injection) | 对象不自己创建依赖，由容器按声明组装 |
| [模块化](/concepts/modularity) | 把应用拆成边界清楚、可独立替换的模块 |
| [微内核](/concepts/microkernel) | 内核只留最小的机制，能力都由可插拔的部件提供 |
| [管道与中间件](/concepts/middleware) | 请求依次穿过一串处理环节，每个环节只管一件事 |
| [面向切面编程](/concepts/aop) | 把日志、事务、权限这类横切逻辑从业务代码里分离出去 |
| [渐进式框架](/concepts/progressive) | 从最小可用起步，按需逐步加入能力 |
| [语言中立规范与多语言 SDK](/concepts/language-neutral) | 先写与语言无关的规范，再由各语言实现并用一致性测试对齐 |

### 业务与数据

| 概念 | 一句话 |
| --- | --- |
| [领域驱动设计](/concepts/ddd) | 以业务领域为中心建模：聚合、实体、值对象、领域事件 |
| [CQRS](/concepts/cqrs) | 把改数据的命令与读数据的查询分开设计 |
| [事件驱动](/concepts/event-driven) | 以「发生了什么」的事件串联系统，而不是直接互相调用 |
| [多租户](/concepts/multi-tenancy) | 一套系统同时服务多家客户，数据互相隔离 |

### 分布式与运维

| 概念 | 一句话 |
| --- | --- |
| [缓存](/concepts/caching) | 用更快的存储保存计算或查询结果，换取速度 |
| [消息队列](/concepts/message-queue) | 生产者与消费者经队列异步传递消息，削峰、解耦、可重试 |
| [分布式锁](/concepts/distributed-lock) | 多个实例之间对同一资源的互斥 |
| [可观测性](/concepts/observability) | 用日志、指标与追踪从外部看清系统内部发生了什么 |

## 与另两站的分工

XiHan 生态有三个文档站，各自的概念章只讲自己负责的概念，互不重复：

| 文档站 | 负责的概念 |
| --- | --- |
| 本站（框架） | 后端运行平台、协议与接口、框架架构、业务建模与分布式基础设施，即本页列出的全部概念 |
| [视图组件站的概念章](https://ui.docs.xihanfun.com/concepts/) | 前端基础、Vue、React、Web Components、Headless 组件、设计令牌、无障碍等 |
| [基础应用站的概念章](https://basicapp.docs.xihanfun.com/concepts/) | 前后端分离、中后台、多租户 SaaS 业务、RBAC 与 ABAC、JWT 与 OAuth、OIDC、实时通信、部署运维等 |

同一个词在不同站侧重不同。例如「多租户」：本站讲租户怎样解析、数据怎样隔离这些机制；基础应用站讲 SaaS 业务里的租户、套餐与运营。遇到跨站的话题时，先在负责它的站上读概念，再回到本站看框架的落地。

## 下一步

- 刚入门：从 [.NET 与 ASP.NET Core](/concepts/dotnet) 开始
- 已经熟悉 .NET：直接读[核心概念](/getting-started/concepts)，再按需回来查本章
- 想知道框架为什么这样设计：[设计哲学](/appendix/philosophy)与[为什么是曦寒](/appendix/why)
