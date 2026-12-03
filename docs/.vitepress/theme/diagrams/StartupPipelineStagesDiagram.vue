<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const first = ["Ingress", "Observe", "Resilience", "Authenticate", "Tenant", "Authorize"];
const second = ["Validate", "Idempotency", "Transaction", "Handle", "Egress"];
</script>

<template>
  <XdFigure caption="每次调用都按固定顺序穿过十一个阶段，入口不论来自哪种协议，业务都只在 Handle 阶段执行" :min-width="780">
    <div class="xd-col is-center">
      <div class="xd-box is-muted">
        <span class="xd-title">入口</span>
        <span class="xd-sub">HTTP · gRPC · MCP · 命令行 · 消息投递 · 作业触发 · 插件回调</span>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-row">
        <template v-for="(stage, index) in first" :key="stage">
          <div class="xd-box stage">{{ stage }}</div>
          <span v-if="index < first.length - 1" class="xd-arrow" />
        </template>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-row">
        <template v-for="(stage, index) in second" :key="stage">
          <div class="xd-box stage" :class="{ 'is-brand': stage === 'Handle' }">{{ stage }}</div>
          <span v-if="index < second.length - 1" class="xd-arrow" />
        </template>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-box is-muted">
        <span class="xd-title">出口</span>
        <span class="xd-sub">Result / Error 翻译回调用方的协议</span>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.stage {
  min-width: 84px;
  padding: 6px 8px;
  font-family: var(--vp-font-family-mono);
  font-size: 12px;
}
</style>
