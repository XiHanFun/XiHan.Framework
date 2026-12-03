<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const outputs = [
  { name: "HTTP", body: "状态码 + Problem Details（application/problem+json）" },
  { name: "gRPC", body: "状态 + 尾部元数据 xihan-error-code，grpc-message 是文案" },
  { name: "MCP", body: "isError 结果，文本「错误码: 文案」" },
  { name: "命令行", body: "退出码 + stderr 一行 JSON（code、detail、traceId）" },
];
</script>

<template>
  <XdFigure caption="操作只返回带错误码与消息键的 Error；KIND 段决定各协议的状态，消息键按调用方语言在出口翻译成文案" :min-width="860">
    <div class="xd-row">
      <div class="xd-col">
        <div class="xd-box is-left">
          <span class="xd-title"><code>HandleAsync</code> 或中间件</span>
          <span class="xd-sub">返回 <code>Error.NotFound(code, key, args)</code></span>
        </div>
        <div class="xd-box is-left is-muted">
          <span class="xd-title">未处理的异常</span>
          <span class="xd-sub">Observe 阶段转成 <code>KERNEL_UNEXPECTED_001</code></span>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-box is-brand">
        <span class="xd-title"><code>Error</code></span>
        <span class="xd-sub"><code>TODOS_<b>NOTFOUND</b>_001</code></span>
        <span class="xd-sub">消息键 <code>todos.not_found</code></span>
        <span class="xd-sub">参数 <code>{ id }</code></span>
      </div>
      <div class="xd-arrow-label">
        <span>KIND → 状态</span>
        <span>消息键 → 调用方语言</span>
        <span class="xd-arrow is-long" />
      </div>
      <div class="xd-col">
        <div v-for="output in outputs" :key="output.name" class="xd-layer">
          <span class="xd-layer-name">{{ output.name }}</span>
          <span class="xd-layer-body">{{ output.body }}</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
