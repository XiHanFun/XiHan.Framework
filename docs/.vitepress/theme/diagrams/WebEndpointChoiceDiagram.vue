<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="同一个 HTTP 入口的三种写法：操作契约拿到全部阶段，管道内的普通端点少了按契约的校验，绕过管道的端点只剩 ASP.NET Core 自己的能力" :min-width="860">
    <table class="xd-table">
      <thead>
        <tr>
          <th />
          <th>操作契约<br /><code>MapXiHanOperations</code></th>
          <th>管道内的普通端点<br /><code>UseXiHan()</code> 之后的 <code>MapGet</code> 等</th>
          <th>绕过管道的端点<br /><code>BypassXiHanPipeline</code></th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>适合</td>
          <td class="xd-good">JSON 进出、要发布到多种协议</td>
          <td class="xd-good">文件、文本、重定向、只在 HTTP 上有意义的入口</td>
          <td class="xd-mid">SignalR Hub、SSE 这类长连接</td>
        </tr>
        <tr>
          <td>调用上下文</td>
          <td class="xd-good"><code>HandleAsync</code> 的参数</td>
          <td class="xd-good"><code>FindXiHanContext()</code></td>
          <td class="xd-bad">没有；要调内核时自己建</td>
        </tr>
        <tr>
          <td>认证与租户</td>
          <td class="xd-good">Authenticate、Tenant 阶段</td>
          <td class="xd-good">Authenticate、Tenant 阶段</td>
          <td class="xd-mid">ASP.NET Core 认证方案 <code>XiHan</code></td>
        </tr>
        <tr>
          <td>授权要求</td>
          <td class="xd-good">契约的权限或策略，叠加端点上的要求</td>
          <td class="xd-good"><code>RequireXiHan*</code>，Authorize 阶段判定</td>
          <td class="xd-mid"><code>RequireAuthorization</code>，ASP.NET Core 判定</td>
        </tr>
        <tr>
          <td>Schema 校验与只读事务</td>
          <td class="xd-good">有</td>
          <td class="xd-bad">没有</td>
          <td class="xd-bad">没有</td>
        </tr>
        <tr>
          <td>失败的格式</td>
          <td class="xd-good">Problem Details</td>
          <td class="xd-good"><code>SetOutcome</code> 后由宿主写 Problem Details</td>
          <td class="xd-mid">自己用 <code>ProblemResponse</code> 写</td>
        </tr>
        <tr>
          <td>截止时间与停机</td>
          <td class="xd-good">受截止时间约束，未就绪时 503</td>
          <td class="xd-good">受截止时间约束，未就绪时 503</td>
          <td class="xd-mid">不受约束，未就绪也能访问</td>
        </tr>
        <tr>
          <td>OpenAPI 文档</td>
          <td class="xd-good">自动收录</td>
          <td class="xd-mid">有描述元数据才收录，JSON 要引用操作的 Schema</td>
          <td class="xd-mid">同左；Hub 没有描述元数据，不进文档</td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
