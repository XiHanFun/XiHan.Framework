<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;

const samples = [
  { x: 80, label: "采样 1", sub: "StartAsync 同步" },
  { x: 260, label: "采样 2", sub: "" },
  { x: 440, label: "采样 3", sub: "" },
  { x: 620, label: "采样 4", sub: "" },
];
</script>

<template>
  <XdFigure caption="使用率与速率是相邻两次采样之差：启动时同步采第一次，此后按间隔采；读取只拿最近算出的值，第一个间隔内为 null" :min-width="720">
    <svg class="xd-svg" width="700" height="230" viewBox="0 0 700 230" role="img" aria-label="后台采样时间线">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <rect class="xd-s-plain" x="80" y="40" width="180" height="44" rx="6" stroke-dasharray="5 4" />
      <text class="xd-s-text" x="170" y="60" text-anchor="middle">读取返回 null</text>
      <text class="xd-s-sub" x="170" y="76" text-anchor="middle">还没有两次采样可比</text>

      <rect class="xd-s-brand" x="260" y="40" width="180" height="44" rx="6" />
      <text class="xd-s-text" x="350" y="60" text-anchor="middle">返回 1 → 2 的差值</text>
      <text class="xd-s-sub" x="350" y="76" text-anchor="middle">CPU、进程 CPU、网卡速率</text>

      <rect class="xd-s-brand" x="440" y="40" width="180" height="44" rx="6" />
      <text class="xd-s-text" x="530" y="60" text-anchor="middle">返回 2 → 3 的差值</text>
      <text class="xd-s-sub" x="530" y="76" text-anchor="middle">一次采样失败：保留上一次的值</text>

      <line class="xd-s-line" x1="40" y1="130" x2="676" y2="130" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="676" y="150" text-anchor="end">时间</text>

      <g v-for="sample in samples" :key="sample.x">
        <circle class="xd-s-brand" :cx="sample.x" cy="130" r="6" />
        <text class="xd-s-title" :x="sample.x" y="112" text-anchor="middle">{{ sample.label }}</text>
        <text v-if="sample.sub" class="xd-s-sub" :x="sample.x" y="154" text-anchor="middle">{{ sample.sub }}</text>
      </g>

      <line class="xd-s-line is-dash" x1="80" y1="172" x2="260" y2="172" />
      <text class="xd-s-mono" x="170" y="190" text-anchor="middle">SampleIntervalSeconds</text>
      <text class="xd-s-sub" x="170" y="208" text-anchor="middle">缺省 5，取值 (0, 3600]</text>
      <text class="xd-s-sub" x="450" y="190" text-anchor="middle">读取不睡眠、不等采样，任何时刻都立即返回</text>
    </svg>
  </XdFigure>
</template>
