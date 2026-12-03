<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;
</script>

<template>
  <XdFigure caption="主题 orders 在 RabbitMQ 上：交换机按路由键把消息复制给竞争队列与每个实例的广播队列，竞争队列由各实例轮流消费，用完次数的进死信队列" :min-width="810">
    <svg class="xd-svg" width="800" height="330" viewBox="0 0 800 330" role="img" aria-label="RabbitMQ 拓扑">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <rect class="xd-s-box" x="10" y="92" width="110" height="56" rx="6" />
      <text class="xd-s-title" x="65" y="115" text-anchor="middle">发布方</text>
      <text class="xd-s-sub" x="65" y="134" text-anchor="middle">mandatory · 等确认</text>

      <rect class="xd-s-brand" x="178" y="87" width="130" height="66" rx="6" />
      <text class="xd-s-title" x="243" y="112" text-anchor="middle">交换机 xihan</text>
      <text class="xd-s-sub" x="243" y="131" text-anchor="middle">direct · 持久</text>

      <rect class="xd-s-brand" x="380" y="14" width="200" height="50" rx="6" />
      <text class="xd-s-mono" x="480" y="35" text-anchor="middle">xihan.orders</text>
      <text class="xd-s-sub" x="480" y="53" text-anchor="middle">竞争 · 持久队列</text>

      <rect class="xd-s-box" x="380" y="95" width="200" height="50" rx="6" />
      <text class="xd-s-mono" x="480" y="116" text-anchor="middle">xihan.orders@A</text>
      <text class="xd-s-sub" x="480" y="134" text-anchor="middle">广播 · 独占、随连接删除</text>

      <rect class="xd-s-box" x="380" y="176" width="200" height="50" rx="6" />
      <text class="xd-s-mono" x="480" y="197" text-anchor="middle">xihan.orders@B</text>
      <text class="xd-s-sub" x="480" y="215" text-anchor="middle">广播 · 独占、随连接删除</text>

      <rect class="xd-s-plain" x="380" y="258" width="200" height="50" rx="6" stroke-dasharray="5 4" />
      <text class="xd-s-mono" x="480" y="279" text-anchor="middle">xihan.orders.dlq</text>
      <text class="xd-s-sub" x="480" y="297" text-anchor="middle">死信 · 持久队列</text>

      <rect class="xd-s-box" x="650" y="40" width="140" height="70" rx="6" />
      <text class="xd-s-title" x="720" y="68" text-anchor="middle">实例 A</text>
      <text class="xd-s-sub" x="720" y="88" text-anchor="middle">预取 PrefetchCount</text>

      <rect class="xd-s-box" x="650" y="150" width="140" height="70" rx="6" />
      <text class="xd-s-title" x="720" y="178" text-anchor="middle">实例 B</text>
      <text class="xd-s-sub" x="720" y="198" text-anchor="middle">手动确认</text>

      <line class="xd-s-line" x1="120" y1="120" x2="174" y2="120" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="147" y="60" text-anchor="middle">路由键</text>
      <text class="xd-s-mono" x="147" y="76" text-anchor="middle">xihan.orders</text>

      <path class="xd-s-line is-brand" d="M308,112 C340,112 345,39 376,39" :marker-end="`url(#${arrowBrand})`" />
      <line class="xd-s-line" x1="308" y1="120" x2="376" y2="120" :marker-end="`url(#${arrow})`" />
      <path class="xd-s-line" d="M308,128 C340,128 345,201 376,201" :marker-end="`url(#${arrow})`" />

      <path class="xd-s-line is-brand" d="M580,39 C615,39 615,65 646,65" :marker-end="`url(#${arrowBrand})`" />
      <path class="xd-s-line is-brand" d="M580,45 C625,45 615,175 646,175" :marker-end="`url(#${arrowBrand})`" />
      <path class="xd-s-line" d="M580,120 C615,120 615,95 646,95" :marker-end="`url(#${arrow})`" />
      <path class="xd-s-line" d="M580,201 C615,201 615,205 646,205" :marker-end="`url(#${arrow})`" />

      <path class="xd-s-line is-dash" d="M720,220 L720,283 L584,283" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="728" y="250">竞争订阅用完次数</text>
      <text class="xd-s-sub" x="728" y="266">经默认交换机写入</text>

      <text class="xd-s-sub" x="10" y="250">重试：尝试号写进 x-xihan-attempt，</text>
      <text class="xd-s-sub" x="10" y="268">经默认交换机发回所消费队列的队尾</text>
    </svg>
  </XdFigure>
</template>
