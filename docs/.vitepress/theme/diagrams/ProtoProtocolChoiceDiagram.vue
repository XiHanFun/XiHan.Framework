<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="按调用方选载体：同一份契约在各载体上只是线格式、凭据来源与失败的表达方式不同" :min-width="980">
    <table class="xd-table">
      <thead>
        <tr>
          <th>维度</th>
          <th>HTTP</th>
          <th>gRPC</th>
          <th>MCP</th>
          <th>命令行</th>
          <th>CloudEvents</th>
          <th>入站 Webhook</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>调用方</td>
          <td>浏览器、通用 HTTP 客户端</td>
          <td>服务之间、任何语言的 gRPC 客户端</td>
          <td>大模型客户端</td>
          <td>运维脚本、CI、本机的 MCP 客户端</td>
          <td>推事件的外部系统</td>
          <td>支付、短信等第三方平台</td>
        </tr>
        <tr>
          <td>映射的单位</td>
          <td>操作 → 路由</td>
          <td>操作 → 一元方法</td>
          <td>操作 → tool</td>
          <td>操作 → 命令</td>
          <td>事件类型 → 主题</td>
          <td>接收方 → 内部操作</td>
        </tr>
        <tr>
          <td>线格式</td>
          <td>JSON</td>
          <td>protobuf，由 Schema 推出</td>
          <td>JSON-RPC 2.0</td>
          <td>参数拼成 JSON</td>
          <td>CloudEvents 1.0 三种内容模式</td>
          <td>对方的任意格式</td>
        </tr>
        <tr>
          <td>凭据</td>
          <td><code>Authorization</code> 头</td>
          <td><code>authorization</code> 元数据</td>
          <td>HTTP 头；stdio 取 <code>XIHAN_AUTHORIZATION</code></td>
          <td><code>--authorization</code> 或 <code>XIHAN_AUTHORIZATION</code></td>
          <td>外层认证 + 宿主加的权限</td>
          <td>接收方验签，服务主体 <code>Webhook</code></td>
        </tr>
        <tr>
          <td>失败怎么表达</td>
          <td>HTTP 状态 + Problem Details</td>
          <td>gRPC 状态 + 尾部 <code>xihan-error-code</code></td>
          <td><code>isError</code> 结果；协议错误走 JSON-RPC 错误</td>
          <td>stderr 一行 JSON + 退出码</td>
          <td>Problem Details，发送方重试</td>
          <td>接收方按对方的格式应答</td>
        </tr>
        <tr>
          <td>流式</td>
          <td><span class="xd-mid">见实时通信</span></td>
          <td><span class="xd-bad">只有一元方法</span></td>
          <td><span class="xd-bad">不开 SSE</span></td>
          <td><span class="xd-bad">一次一条</span></td>
          <td><span class="xd-mid">batch 一次多条</span></td>
          <td><span class="xd-bad">一次一条</span></td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
