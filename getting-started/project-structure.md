来源：https://framework.docs.xihanfun.com/getting-started/project-structure

# 项目结构建议

这一页按规模给出解决方案的组织方式：小项目一个项目就够，大项目怎样拆出能力包、装配项目与多个宿主，跨仓库协作时怎样分包与对齐版本。它是建议而不是约束：框架不扫描目录，也不靠文件位置推断任何东西。

## 为什么需要约定

框架的装配是显式的：每个特性都要 `UseFeature`，每个操作都由生成器登记。目录结构因此不影响运行，但会影响人：新同事打开仓库，应该一眼看出哪里是宿主、哪里是业务、哪里决定用哪个数据库。框架自己的仓库按「目录即子命名空间」组织，应用沿用同一条规则最省心。

> 图：小项目一个项目、按目录分特性；大项目把能力包、装配与宿主拆成项目，依赖只朝一个方向：宿主引用装配项目，装配项目引用能力包与 Provider，能力包只引用框架的抽象包

## 小项目：一个项目

只有一个宿主、一个团队时，一个项目足够。按业务区分目录，一个目录一个特性：

```text
Shop/
├─ Shop.csproj
├─ Program.cs                        装配与端点映射
├─ appsettings.json
├─ xihan.app.json                    应用清单，xihan pack 由它生成部署产物
├─ ShopJsonContext.cs                源生成的序列化上下文
├─ ShopMessages.cs                   消息键常量
├─ Localization/                     每种支持的语言一个文件
│  ├─ en-US.json
│  └─ zh-CN.json
├─ Orders/
│  ├─ OrdersFeature.cs               特性：清单 + Configure
│  ├─ Order.cs                       实体
│  ├─ CreateOrder.cs                 一个操作一个文件
│  ├─ PlaceOrderRequest.cs           请求与响应类型
│  └─ OrderPlacedHandler.cs          消息处理器
└─ Catalog/
   └─ CatalogFeature.cs
```

仓库里的 `framework/samples/SimpleApp` 就是这个形状，见[示例说明](/appendix/samples#simpleapp)。

出现下面任一情况时，再拆成多个项目：

- 要第二个宿主（命令行工具、后台节点），而它要复用同一组特性。
- 不同团队各自负责一块业务，希望编译边界挡住随手的跨区引用。
- 某块能力要给别的应用复用。

## 大项目：拆成多个项目

```text
Shop/
├─ Shop.slnx
├─ Directory.Build.props              共享的编译属性：Nullable、警告即错误
├─ Directory.Packages.props           中央包版本
├─ src/
│  ├─ Shop.Orders/                    能力包：订单
│  ├─ Shop.Catalog/                   能力包：商品
│  ├─ Shop.Catalog.Contracts/         可选：别的能力包要类型化调用商品操作时，放请求、响应与事件类型
│  ├─ Shop.Composition/               装配：选组合包与 Provider、DbContext、登记全部能力包
│  ├─ Shop.Host/                      Web 宿主：Program.cs、appsettings.json、xihan.app.json
│  └─ Shop.Cli/                       命令行宿主：运维命令与 MCP stdio
└─ test/
   ├─ Shop.Orders.Tests/
   └─ Shop.Host.Tests/
```

依赖只朝一个方向：宿主引用装配项目，装配项目引用能力包与 Provider 包，能力包只引用框架的抽象包。几条原则：

- 宿主只做映射。`Program.cs` 里是 `AddXiHan`、协议特性、`UseXiHan` 与几个 `Map*`，不写业务，也不决定用哪个数据库。
- 一个能力包一个项目、一个清单 ID。清单 ID 的格式固定是 `xihan.<领域>.<名称>`（如 `xihan.shop.orders`），应用自己的包也一样，不合格式时构建清单就抛出。
- 能力包不引用 Provider 包。用哪个数据库、哪个缓存由装配项目决定，换 Provider 时能力包不动。
- 能力包之间不互相引用。跨包协作经消息（[领域事件](/messaging/domain-events)、[发布订阅](/messaging/pubsub)），或经 `IOperationInvoker` 按操作 ID 调用对方的操作，见[在进程内调用操作](/web/operations#在进程内调用操作)。要类型化调用时，把被调方的请求与响应类型拆进 `*.Contracts` 项目，调用方只引用它。
- 中央包版本写在 `Directory.Packages.props`，框架包共用一个版本属性，见[多个项目统一版本](/getting-started/installation#多个项目统一版本)。

### 一个能力包的内部

目录即子命名空间，最多一层：

```text
Shop.Orders/
├─ Shop.Orders.csproj
├─ OrdersFeature.cs                   特性：清单 + Configure
├─ OrdersMessages.cs                  消息键常量
├─ OrdersJsonContext.cs               源生成的序列化上下文
├─ Localization/
│  ├─ en-US.json
│  └─ zh-CN.json
├─ Entities/
│  └─ Order.cs
├─ Operations/
│  ├─ CreateOrder.cs
│  └─ CreateOrderRequest.cs
└─ Events/
   ├─ OrderPlaced.cs                  领域事件
   └─ OrderPlacedHandler.cs           消息处理器
```

项目文件只引用抽象包与开发期依赖：

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <RootNamespace>Shop.Orders</RootNamespace>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="XiHan.Framework.Domain" />
    <PackageReference Include="XiHan.Framework.Persistence.Abstractions" />
    <PackageReference Include="XiHan.Framework.Security.Abstractions" />
    <PackageReference Include="XiHan.Framework.Localization.Abstractions" />
    <PackageReference Include="XiHan.Framework.Kernel.Generators" PrivateAssets="all" />
    <PackageReference Include="XiHan.Framework.Persistence.Generators" PrivateAssets="all" />
  </ItemGroup>

  <ItemGroup>
    <!-- 本地化文件以固定逻辑名嵌入，与框架包同一格式 -->
    <EmbeddedResource Include="Localization/*.json" LogicalName="Localization/%(Filename)%(Extension)" />
  </ItemGroup>
</Project>
```

特性在 `Configure` 里登记本包的一切，宿主不必知道包里有什么：

```csharp
public void Configure(FeatureContext context)
{
    // Persistence.Generators 从实体类生成的仓储登记
    context.Services.AddGeneratedRepositories();
    // 本包的消息目录，与框架包的做法相同
    context.Services.AddMessageCatalog(MessageCatalog.FromEmbeddedResources(OrdersMessages.CatalogName, typeof(OrdersMessages)));
    context.AddPermission(new PermissionDefinition(OrdersFeature.WritePermission, "Place orders"));
    // Kernel.Generators 从 [Operation] 生成的操作登记
    context.AddGeneratedOperations();
}
```

几个容易放错的地方：

- 生成的 `AddGeneratedOperations` 与 `AddGeneratedRepositories` 放在项目的 `RootNamespace` 下。生成器只读本项目的源码，所以操作、请求响应类型与序列化上下文要在同一个项目里，上下文可以是 `internal`。
- 操作的请求与响应由框架按生成器取到的元数据编解码，宿主不用为它们配置 `ConfigureHttpJsonOptions`。只有宿主里的最小 API 端点返回自定义类型时才要配，见[端点返回值与解析链](/common/serialization#端点返回值与解析链)。
- 消息键以能力包的领域词开头（`shop.orders.not_found`），各包的目录互不冲突。
- 每个项目写一行 `[assembly: OperationDefaults(Expose = …)]` 定下操作缺省暴露到哪些协议，见[操作契约](/web/operations#程序集级缺省)。

### 装配项目与 DbContext

装配项目把「这个应用由什么组成」写成一个扩展方法，每个宿主调用它：

```csharp
// Shop.Composition/ShopComposition.cs
public static class ShopComposition
{
    public static AppBuilder UseShop(this AppBuilder builder) => builder
        .UseStandardProfile()
        .UseFeature(new EntityFrameworkCorePersistenceFeature<ShopDbContext>(
            static (binding, options) => options.UseNpgsql(binding.ValueOrThrow().Value)))
        .UseFeature<RedisCachingFeature>()
        .UseFeature<OrdersFeature>()
        .UseFeature<CatalogFeature>();
}
```

EF Core 的 `DbContext` 也放在这里，因为它要看到全部能力包的实体。能力包不引用 EF Core，生成器不会在那里生成 `ApplyGeneratedEntities`，所以在 `DbContext` 里逐个登记，最后调用一次持久化约定：

```csharp
// Shop.Composition/ShopDbContext.cs
public sealed class ShopDbContext(DbContextOptions<ShopDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Order>();
        modelBuilder.Entity<Product>();
        // 在登记全部实体、配置完表名之后调用
        modelBuilder.ApplyPersistenceConventions(Database);
    }
}
```

装配了用数据库存储的框架特性（如 `MultiTenancy.Database`、发件箱）时，它们的记录类型也要登记进这个模型，见 [EF Core Provider](/persistence/entity-framework-core#应用自有-dbcontext-与约定)。

### 宿主的 Program.cs

Web 宿主只加协议与映射：

```csharp
// Shop.Host/Program.cs
var builder = WebApplication.CreateBuilder(args);

builder.AddXiHan(xihan => xihan
    .UseShop()
    .UseFeature<HttpProtocolFeature>());

var app = builder.Build();

app.UseXiHan();
app.MapXiHanHealth();
app.MapXiHanOperations();
app.MapXiHanOpenApi();

app.Run();
```

命令行宿主用同一个 `UseShop()`，换成通用宿主与命令行运行器：

```csharp
// Shop.Cli/Program.cs
var builder = Host.CreateApplicationBuilder(args);

builder.AddXiHan(xihan => xihan
    .UseShop()
    .UseFeature<McpProtocolFeature>());
builder.Services.AddXiHanCommandLine();

return await builder.Build().RunXiHanCommandLineAsync(args);
```

`dotnet Shop.Cli.dll operations` 列出两边共用的操作，`dotnet Shop.Cli.dll orders create --name Ada` 经完整管道调用（带权限的操作要用 `--authorization` 给出凭据），`mcp` 命令以 stdio 提供 MCP，见[命令行宿主](/protocols/command-line)。

## 配置文件

`appsettings.json` 按配置节组织，框架的键在 `XiHan:<领域>` 下，应用自己的选项放在单独的根节：

```json
{
  "XiHan": {
    "Kernel": { "StartTimeoutSeconds": 30, "StopTimeoutSeconds": 30 },
    "Bindings": {
      "db": { "type": "connection:relational", "value": "Host=localhost;Database=shop;Username=dev;Password=<密码>" },
      "cache": "localhost:6379"
    }
  },
  "Shop": {
    "Orders": { "MaxLines": 100 }
  }
}
```

连接信息放在资源绑定 `XiHan:Bindings:<名称>` 下，Provider 从绑定取值，见[资源绑定](/configuration/bindings)；各配置节的键见[配置模型与选项](/configuration/options)与各包页。部署时用环境变量覆盖，分隔符是双下划线：`XiHan__Bindings__db__value`、`XiHan__Bindings__cache`。口令不要提交进仓库，用环境变量、Kubernetes Secret 挂载的绑定目录或[远程配置与密钥](/configuration/remote)。

多个宿主各有一份 `appsettings.json`，绑定名相同，各自指向同一套外部设施。

## 多个宿主与节点角色

「多个宿主」有两种，常常同时出现：

| 形式 | 做法 | 适合 |
| --- | --- | --- |
| 不同类型的宿主 | Web 宿主与命令行宿主各一个项目，共用装配项目 | 对外服务与运维工具、AI 客户端的 stdio 入口 |
| 同一个宿主分角色部署 | 同一个镜像部署两次，配置 `XiHan:Hosting:Roles` 分别为 `http` 与 `worker` | 接口与后台处理（消息消费、调度、工作流轮询）分开扩容 |

分角色部署时，没有 `http` 角色的节点不映射协议端点，只留探针；没有 `worker` 角色的节点不消费消息、不运行作业。消息、调度与工作流此时要用共享的 Provider，见[按节点角色启动](/startup/lifecycle#按节点角色启动)。

## 多个仓库

能力包由不同团队、不同仓库维护时：

- 能力包仓库把包发布到内部 NuGet 源，应用仓库以 `PackageReference` 引用。能力包对外的契约是特性类、清单里的能力 ID 与操作 ID；改操作 ID 等于改所有协议上的接口。
- 能力包仍只引用框架的抽象包。Provider 的选择、`DbContext` 与配置都留在应用仓库的装配项目里。
- 框架的全部包共享一条版本线。各仓库用中央包管理写同一个框架版本，换版本时一起改，避免同一个应用里混入不同版本的框架包。
- 需要独立发布节奏、进程隔离或用别的语言实现的能力，考虑做成插件而不是能力包，见[插件概览](/plugins/overview)与[规范与多语言](/appendix/spec)。

## 常见问题

### 能力包要不要再拆成 Domain、Application、Infrastructure 三层

不建议。操作就是应用层，实体就是领域层，基础设施由 Provider 提供并在装配项目里选定。再拆三个项目只会多出一堆只有接口的程序集，一个能力包内部用目录分区足够。

### 请求与响应类型放在哪

放在操作旁边，或者放在 `Operations/` 下的独立文件里，并登记到本能力包的序列化上下文。只有别的能力包要类型化调用它们时，才拆进 `*.Contracts` 项目。

### 本地化文件每个能力包一份还是全应用一份

每个能力包一份，由它的特性在 `Configure` 里 `AddMessageCatalog`。消息键以能力包的领域词开头，互不冲突。

### 引用了能力包，宿主里却找不到它的操作

引用不等于装配：能力包的特性要在 `UseShop()` 或宿主的 `AddXiHan` 里 `UseFeature`，特性的 `Configure` 里要调用 `AddGeneratedOperations()`。用 `dotnet <宿主>.dll operations`（命令行宿主）或 `/openapi.json`（Web 宿主）确认登记结果。

## 下一步

- [示例说明](/appendix/samples)：仓库里各示例演示了什么、怎样运行
- [装配入口](/startup/bootstrap)：`AddXiHan` 与 `AppBuilder` 的全部用法
