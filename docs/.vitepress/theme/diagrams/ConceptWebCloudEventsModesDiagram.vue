<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const modes = [
  {
    name: "binary",
    note: "属性放在 ce-* 头里，请求体就是数据",
    lines: [
      "POST /events",
      "ce-specversion: 1.0",
      "ce-id: evt-42",
      "ce-source: /shop",
      "ce-type: orders.placed",
      "Content-Type: application/json",
      "",
      '{"orderId":"42"}',
    ],
  },
  {
    name: "structured",
    note: "属性与数据一起写进一个 JSON 文档",
    lines: [
      "POST /events",
      "Content-Type: application/cloudevents+json",
      "",
      "{",
      '  "specversion": "1.0",',
      '  "id": "evt-42",',
      '  "source": "/shop",',
      '  "type": "orders.placed",',
      '  "data": {"orderId":"42"}',
      "}",
    ],
  },
  {
    name: "batch",
    note: "一次请求带多个 structured 事件",
    lines: [
      "POST /events",
      "Content-Type: application/cloudevents-batch+json",
      "",
      "[",
      '  {"specversion":"1.0", "id":"evt-42", ...},',
      '  {"specversion":"1.0", "id":"evt-43", ...}',
      "]",
    ],
  },
];
</script>

<template>
  <XdFigure caption="同一个事件在 HTTP 上的三种内容模式：binary 把属性放进头，structured 把属性与数据写进一个 JSON 文档，batch 一次带多个 structured 事件" :min-width="900">
    <div class="xd-row is-top">
      <div v-for="mode in modes" :key="mode.name" class="xd-group xd-fill">
        <span class="xd-group-label">{{ mode.name }}：{{ mode.note }}</span>
        <pre class="wire">{{ mode.lines.join("\n") }}</pre>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.wire {
  margin: 0;
  padding: 8px 10px;
  border: 1px solid var(--vp-c-divider);
  border-radius: 6px;
  background: var(--vp-c-bg);
  color: var(--vp-c-text-1);
  font-family: var(--vp-font-family-mono);
  font-size: 12px;
  line-height: 1.6;
  white-space: pre;
  text-align: left;
}
</style>
