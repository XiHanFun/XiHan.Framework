# XiHan.Framework.Configuration.Nacos

## 关于

`XiHan.Framework.Configuration.Nacos` 是远程配置的 Nacos 提供程序，直接使用 Nacos 的 HTTP 接口，不依赖 SDK：2.x 用 v1 的配置接口，3.x 用 v3 的客户端接口，缺省按地址自动探测。把 Nacos 的 `dataId` 挂到配置树上，变化时自动重载。

## 主要特性

* 感知变化后整份配置替换并触发重载：2.x 长轮询，3.x 按轮询间隔比较内容 MD5
* `ApiVersion`：缺省 `Auto` 逐个地址探测，也可写死 `V1` 或 `V3`
* 支持 `Json` 与 `Properties` 格式：`Json` 的读法与 `appsettings.json` 相同（照收注释与尾逗号，布尔读成 `True` / `False`），`Properties` 每行 `a.b=c` 或 `a.b:c`、键里的点换成 `:`
* 配置键不区分大小写：一份文档里同一个键出现两次（含只差大小写的）时整份文档不合法（`CONFIGURATION_VALIDATION_001`），不取其中任何一个
* 支持用户名密码登录与多个服务地址按序尝试
* 地址与凭据可来自资源绑定 `nacos`
* 服务端交来的配置内容与接口应答按宽松的 UTF-8 解码：非法的字节换成 U+FFFD，不报错。这是读自第三方服务的文本，不在 RFC-0001「写出与转交」之内（ADR-0320）

## 如何使用

### 安装

```bash
dotnet add package XiHan.Framework.Configuration.Nacos
```

### 使用

在构建配置时挂接；`dataId` 为 `orders` 的内容出现在 `Orders` 节下：

```csharp
builder.Configuration.AddXiHanNacos(
    new NacosOptions { ServerAddresses = ["http://localhost:8848"], UserName = "nacos", Password = "<password>" },
    new RemoteConfigurationOptions("orders") { Prefix = "Orders", PollInterval = TimeSpan.FromSeconds(15) });

// 需要在容器里取用 IRemoteConfigurationClient 时
builder.AddXiHan(x => x.UseFeature<NacosConfigurationFeature>());
```

```json
{ "XiHan": { "Configuration": { "Nacos": { "ServerAddresses": "http://nacos-a:8848,http://nacos-b:8848", "Group": "DEFAULT_GROUP", "Format": "Json" } } } }
```

首次加载失败或超时（`LoadTimeout`，缺省 10 秒）时启动失败，允许缺失的配置源在 `RemoteConfigurationOptions` 里设 `Optional = true`。

配置了用户名或密码时，非本机的 `http` 地址会让建客户端时抛出；改用 `https`，链路另有保护时才设 `AllowInsecureHttp = true`。

`Group` 与 `Tenant` 有孤立的代理项时启动失败；命名空间（即 `dataId`）的同一条在 `RemoteConfigurationOptions` 的构造里核对（ADR-0321）。

## 主要类型

此库提供的主要类型：

* `AddXiHanNacos`：配置源扩展方法
* `NacosOptions`：服务地址、分组、命名空间、格式、接口版本、凭据与超时
* `NacosApiVersion`：`Auto`、`V1`、`V3`
* `NacosConfigFormat`：`Json`、`Properties`
* `NacosConfigurationClient`：`IRemoteConfigurationClient` 的实现，没有容器时用 `Create` 自建
* `NacosConfigurationFeature`：登记 `IRemoteConfigurationClient`

## 更多文档

* [概念文档](https://framework.docs.xihanfun.com/packages/configuration-nacos)

## 相关包

* 配置抽象：[XiHan.Framework.Configuration.Abstractions](https://www.nuget.org/packages/XiHan.Framework.Configuration.Abstractions)
* 一致性套件：[XiHan.Framework.Configuration.Conformance](https://www.nuget.org/packages/XiHan.Framework.Configuration.Conformance)

## 反馈与贡献

`XiHan.Framework.Configuration.Nacos` 以 [MIT 许可证](https://licenses.nuget.org/MIT) 开源。欢迎到 [GitHub 仓库](https://github.com/XiHanFun/XiHan.Framework) 提交问题和贡献。
