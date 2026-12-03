<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const outcomes = [
  { name: "Complete", note: "处理器全部成功：确认", y: 8, brand: true },
  { name: "Retry", note: "失败、未到上限：尝试号加一，重投", y: 66, brand: false },
  { name: "DeadLetter", note: "竞争订阅用完次数：进死信", y: 124, brand: false },
  { name: "Discard", note: "广播订阅用完次数：丢弃", y: 182, brand: false },
  { name: "Abandon", note: "被停止打断：不了结、不计尝试", y: 240, brand: false },
];
</script>

<template>
  <XdFigure caption="代理收到一条消息先解码，再经 MessageDeliveryAttempt 派发一次，按得出的了结方式确认、重投、进死信、丢弃或留给代理" :min-width="830">
    <svg class="xd-svg" width="826" height="300" viewBox="0 0 826 300" role="img" aria-label="一次投递的了结方式">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <rect class="xd-s-box" x="10" y="118" width="96" height="56" rx="6" />
      <text class="xd-s-title" x="58" y="141" text-anchor="middle">收到消息</text>
      <text class="xd-s-sub" x="58" y="160" text-anchor="middle">带尝试号</text>

      <rect class="xd-s-box" x="136" y="118" width="170" height="56" rx="6" />
      <text class="xd-s-title" x="221" y="141" text-anchor="middle">解码信封</text>
      <text class="xd-s-sub" x="221" y="160" text-anchor="middle">CloudEventsFormat.Decode</text>

      <rect class="xd-s-brand" x="336" y="111" width="200" height="70" rx="6" />
      <text class="xd-s-title" x="436" y="134" text-anchor="middle">派发一次</text>
      <text class="xd-s-sub" x="436" y="153" text-anchor="middle">MessageDeliveryAttempt</text>
      <text class="xd-s-sub" x="436" y="170" text-anchor="middle">等服务状态 · 经管道派发 · 归类</text>

      <rect class="xd-s-plain" x="110" y="232" width="300" height="50" rx="6" stroke-dasharray="5 4" />
      <text class="xd-s-title" x="260" y="252" text-anchor="middle">无法解码（Undecodable）</text>
      <text class="xd-s-sub" x="260" y="271" text-anchor="middle">不派发、不重试：竞争订阅进死信，广播订阅丢弃</text>

      <line class="xd-s-line" x1="106" y1="146" x2="132" y2="146" :marker-end="`url(#${arrow})`" />
      <line class="xd-s-line" x1="306" y1="146" x2="332" y2="146" :marker-end="`url(#${arrow})`" />
      <line class="xd-s-line is-dash" x1="221" y1="174" x2="221" y2="228" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="229" y="206">解不开</text>

      <template v-for="outcome in outcomes" :key="outcome.name">
        <path
          class="xd-s-line"
          :class="{ 'is-brand': outcome.brand }"
          :d="`M536,146 C560,146 558,${outcome.y + 22} 582,${outcome.y + 22}`"
          :marker-end="`url(#${outcome.brand ? arrowBrand : arrow})`"
        />
        <rect :class="outcome.brand ? 'xd-s-brand' : 'xd-s-box'" x="586" :y="outcome.y" width="230" height="44" rx="6" />
        <text class="xd-s-mono" x="598" :y="outcome.y + 18">{{ outcome.name }}</text>
        <text class="xd-s-sub" x="598" :y="outcome.y + 35">{{ outcome.note }}</text>
      </template>
    </svg>
  </XdFigure>
</template>
