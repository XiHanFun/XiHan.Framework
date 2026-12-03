<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const chain = [
  { x: 20, name: "Declared", sub: "清单已声明" },
  { x: 160, name: "Resolved", sub: "进入图谱" },
  { x: 300, name: "Configured", sub: "Configure 已执行" },
  { x: 440, name: "Started", sub: "StartAsync 执行中" },
];
</script>

<template>
  <XdFigure caption="LifecycleState 的九个状态与合法迁移：Ready 与 Degraded 可服务，Stopped 是唯一终态，Failed 可以回到 Resolved 重新装配" :min-width="900">
    <svg class="xd-svg" width="890" height="330" viewBox="0 0 890 330" role="img" aria-label="生命周期状态机">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <g v-for="(state, index) in chain" :key="state.name">
        <rect class="xd-s-box" :x="state.x" y="40" width="100" height="44" rx="6" />
        <text class="xd-s-mono" :x="state.x + 50" y="59" text-anchor="middle">{{ state.name }}</text>
        <text class="xd-s-sub" :x="state.x + 50" y="76" text-anchor="middle">{{ state.sub }}</text>
        <line v-if="index < chain.length - 1" class="xd-s-line" :x1="state.x + 100" y1="62" :x2="state.x + 136" y2="62" :marker-end="`url(#${arrow})`" />
      </g>

      <rect class="xd-s-group" x="590" y="8" width="150" height="190" rx="8" />
      <text class="xd-s-sub" x="665" y="24" text-anchor="middle">可服务 IsServing()</text>

      <rect class="xd-s-brand" x="615" y="34" width="100" height="40" rx="6" />
      <text class="xd-s-mono" x="665" y="58" text-anchor="middle">Ready</text>

      <rect class="xd-s-brand" x="615" y="140" width="100" height="40" rx="6" />
      <text class="xd-s-mono" x="665" y="164" text-anchor="middle">Degraded</text>

      <line class="xd-s-line is-brand" x1="540" y1="56" x2="611" y2="54" :marker-end="`url(#${arrowBrand})`" />
      <line class="xd-s-line is-brand" x1="540" y1="72" x2="611" y2="152" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-sub" x="575" y="128" text-anchor="middle">缺可选依赖</text>

      <line class="xd-s-line" x1="655" y1="74" x2="655" y2="136" :marker-end="`url(#${arrow})`" />
      <line class="xd-s-line" x1="675" y1="140" x2="675" y2="78" :marker-end="`url(#${arrow})`" />

      <rect class="xd-s-box" x="615" y="250" width="100" height="44" rx="6" />
      <text class="xd-s-mono" x="665" y="269" text-anchor="middle">Draining</text>
      <text class="xd-s-sub" x="665" y="286" text-anchor="middle">不再接收新调用</text>
      <line class="xd-s-line" x1="665" y1="198" x2="665" y2="246" :marker-end="`url(#${arrow})`" />
      <path class="xd-s-line" d="M490,84 L490,272 L611,272" fill="none" :marker-end="`url(#${arrow})`" />

      <rect class="xd-s-plain" x="775" y="250" width="100" height="44" rx="6" />
      <text class="xd-s-mono" x="825" y="269" text-anchor="middle">Stopped</text>
      <text class="xd-s-sub" x="825" y="286" text-anchor="middle">终态 IsTerminal()</text>
      <line class="xd-s-line" x1="715" y1="272" x2="771" y2="272" :marker-end="`url(#${arrow})`" />

      <rect class="xd-s-plain" x="300" y="250" width="100" height="44" rx="6" stroke-dasharray="5 4" />
      <text class="xd-s-mono" x="350" y="269" text-anchor="middle">Failed</text>
      <text class="xd-s-sub" x="350" y="286" text-anchor="middle">记录错误</text>
      <line class="xd-s-line is-dash" x1="350" y1="84" x2="350" y2="246" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="356" y="160">除 Stopped 与 Failed 外</text>
      <text class="xd-s-sub" x="356" y="176">任何状态都可进入</text>
      <path class="xd-s-line is-dash" d="M300,272 L210,272 L210,88" fill="none" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="255" y="264" text-anchor="middle">重新装配</text>
    </svg>
  </XdFigure>
</template>
