<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const inbound = [
  { title: "traceparent", sub: "不合文法当作没有" },
  { title: "baggage", sub: "只收已登记的键；网络入站不收租户与主体" },
  { title: "xihan-deadline", sub: "或 grpc-timeout、--timeout" },
  { title: "Authorization", sub: "凭据，交给 Authenticate 阶段" },
];

const propagated = ["TraceId · SpanId · TraceFlags", "Deadline", "Baggage（已登记的键）"];
const local = ["CancellationToken", "Items：安全上下文 · 结果 · 调用来源 · 类型化条目", "Services：本次调用的作用域", "进程内的其他 xihan.* 键"];

const outbound = [
  { title: "traceparent", sub: "OutgoingTraceParent()" },
  { title: "baggage", sub: "FormatBaggage：只写已登记的键" },
  { title: "xihan-deadline", sub: "DeadlineText.Format，不晚于上游" },
  { title: "CloudEvents 扩展", sub: "xihantenant · xihanprincipal · xihancorrelation · xihanlocale" },
];
</script>

<template>
  <XdFigure caption="载体在 Ingress 翻译进调用上下文，只有追踪、截止时间与已登记的 Baggage 会写到下游；Items、Services 与令牌只在本进程、本次调用内有效" :min-width="900">
    <div class="xd-row is-top">
      <div class="xd-group">
        <span class="xd-group-label">入站载体</span>
        <div class="xd-col">
          <div v-for="item in inbound" :key="item.title" class="xd-box is-left">
            <span class="xd-title">{{ item.title }}</span>
            <span class="xd-sub">{{ item.sub }}</span>
          </div>
        </div>
      </div>

      <span class="xd-arrow-label middle">Ingress<span class="xd-arrow" /></span>

      <div class="xd-group is-brand">
        <span class="xd-group-label">InvocationContext · 本进程</span>
        <div class="xd-col">
          <div class="xd-box is-left is-brand">
            <span class="xd-title">跨进程传播</span>
            <span v-for="item in propagated" :key="item" class="xd-sub">{{ item }}</span>
          </div>
          <div class="xd-box is-left is-muted">
            <span class="xd-title">只在本进程</span>
            <span v-for="item in local" :key="item" class="xd-sub">{{ item }}</span>
          </div>
        </div>
      </div>

      <span class="xd-arrow-label middle">出站<span class="xd-arrow" /></span>

      <div class="xd-group">
        <span class="xd-group-label">出站载体 · 下游进程</span>
        <div class="xd-col">
          <div v-for="item in outbound" :key="item.title" class="xd-box is-left">
            <span class="xd-title">{{ item.title }}</span>
            <span class="xd-sub">{{ item.sub }}</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.middle {
  align-self: center;
}
</style>
