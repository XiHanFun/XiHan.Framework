<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const carriers = [
  { pkg: "Protocols.Http", expose: "Expose.Http", shape: "POST /orders", entry: "MapXiHanOperations()" },
  { pkg: "Protocols.Grpc", expose: "Expose.Grpc", shape: "Orders/Create", entry: "MapXiHanGrpc()" },
  { pkg: "Protocols.Mcp", expose: "Expose.Mcp", shape: "tool orders_create", entry: "MapXiHanMcp() · mcp 命令" },
  { pkg: "Hosting.CommandLine", expose: "Expose.CommandLine", shape: "orders create", entry: "invoke orders.create" },
  { pkg: "Protocols.Webhooks", expose: "不看 Expose", shape: "接收方 → payments.confirm", entry: "MapXiHanWebhooks()" },
];
</script>

<template>
  <XdFigure caption="一份操作契约经登记表发布到多个协议载体，每个载体上的调用都以自己的上下文走同一条内核管道" :min-width="900">
    <div class="xd-row">
      <div class="xd-col is-center">
        <div class="xd-box is-brand">
          <span class="xd-title">操作契约</span>
          <span class="xd-sub"><code>[Operation]</code> + <code>IOperation&lt;TReq, TRes&gt;</code></span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box">
          <span class="xd-title">生成器</span>
          <span class="xd-sub">请求 / 响应 JSON Schema</span>
          <span class="xd-sub"><code>AddGeneratedOperations()</code></span>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-box">
        <span class="xd-title">操作登记表</span>
        <span class="xd-sub">按 <code>Expose</code> 发布</span>
        <span class="xd-sub"><code>Internal</code> 哪里都不发布</span>
      </div>
      <span class="xd-arrow" />
      <div class="xd-group">
        <span class="xd-group-label">协议载体（orders.create 在各处的样子）</span>
        <div class="xd-col">
          <div v-for="carrier in carriers" :key="carrier.pkg" class="xd-box is-left carrier">
            <span class="xd-title">{{ carrier.pkg }}</span>
            <span class="xd-sub"><code>{{ carrier.expose }}</code> · <code>{{ carrier.shape }}</code> · {{ carrier.entry }}</span>
          </div>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-col is-center">
        <div class="xd-box is-brand">
          <span class="xd-title">内核管道</span>
          <span class="xd-sub">Authenticate → Authorize</span>
          <span class="xd-sub">→ Validate → Transaction</span>
          <span class="xd-sub">→ Handle</span>
        </div>
        <div class="xd-box is-muted">
          <span class="xd-title">Protocols.CloudEvents</span>
          <span class="xd-sub">不发布操作：事件类型 → 主题</span>
          <span class="xd-sub">→ <code>IMessageHandler</code>（同样经管道）</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.carrier {
  min-width: 320px;
  padding: 6px 10px;
}
</style>
