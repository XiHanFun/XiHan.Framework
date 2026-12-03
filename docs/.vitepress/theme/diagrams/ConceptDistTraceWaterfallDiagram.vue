<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const spans = [
  { service: "服务 A", name: "POST /orders", note: "ASP.NET Core 请求", x: 150, w: 420, brand: false },
  { service: "服务 A", name: "xihan.invoke · orders.create", note: "", x: 165, w: 395, brand: true },
  { service: "服务 A", name: "GET /stock", note: "HttpClient", x: 190, w: 170, brand: false },
  { service: "服务 B", name: "xihan.invoke · stock.get", note: "", x: 205, w: 140, brand: true },
  { service: "服务 A", name: "orders.reserve", note: "应用打点", x: 380, w: 150, brand: false },
  { service: "服务 C", name: "xihan.invoke · 主题 orders", note: "消息处理器", x: 610, w: 150, brand: true },
];
</script>

<template>
  <XdFigure caption="一条链路的瀑布图：每个 Span 都带同一个 trace-id 与父 Span，跨服务、跨消息代理也能拼成一棵树" :min-width="800">
    <svg class="xd-svg" width="780" height="280" viewBox="0 0 780 280" role="img" aria-label="分布式追踪瀑布图">
      <text class="xd-s-mono" x="150" y="22">trace-id 4bf92f3577b34da6a3ce929d0e0e4736</text>
      <template v-for="(span, index) in spans" :key="span.name">
        <text class="xd-s-sub" x="16" :y="index * 34 + 59">{{ span.service }}</text>
        <rect :class="span.brand ? 'xd-s-brand' : 'xd-s-box'" :x="span.x" :y="index * 34 + 40" :width="span.w" height="26" rx="4" />
        <text class="xd-s-sub" :x="span.x + 8" :y="index * 34 + 57">{{ span.name }}</text>
        <text v-if="span.note" class="xd-s-sub" :x="span.x + span.w + 8" :y="index * 34 + 57">{{ span.note }}</text>
      </template>
      <line class="xd-s-line is-dash" x1="575" y1="100" x2="605" y2="223" />
      <text class="xd-s-accent" x="592" y="160" text-anchor="end">发件箱投递</text>
      <line class="xd-s-line" x1="150" y1="258" x2="770" y2="258" />
      <text class="xd-s-sub" x="770" y="274" text-anchor="end">时间</text>
    </svg>
  </XdFigure>
</template>
