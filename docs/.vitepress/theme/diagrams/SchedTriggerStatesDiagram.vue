<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;
</script>

<template>
  <XdFigure caption="触发器的状态（TriggerState）：抢占、阻塞、暂停与完成都记在存储里，状态查询读到的就是这一份" :min-width="780">
    <svg class="xd-svg" width="760" height="360" viewBox="0 0 760 360" role="img" aria-label="触发器状态机">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <rect class="xd-s-box" x="30" y="20" width="140" height="50" rx="25" />
      <text class="xd-s-mono" x="100" y="50" text-anchor="middle">Paused</text>

      <rect class="xd-s-brand" x="30" y="160" width="140" height="50" rx="25" />
      <text class="xd-s-mono" x="100" y="190" text-anchor="middle">Waiting</text>

      <rect class="xd-s-brand" x="320" y="160" width="140" height="50" rx="25" />
      <text class="xd-s-mono" x="390" y="190" text-anchor="middle">Acquired</text>

      <rect class="xd-s-box" x="320" y="280" width="140" height="50" rx="25" />
      <text class="xd-s-mono" x="390" y="310" text-anchor="middle">Blocked</text>

      <rect class="xd-s-box" x="600" y="70" width="140" height="50" rx="25" />
      <text class="xd-s-mono" x="670" y="100" text-anchor="middle">Complete</text>

      <rect class="xd-s-box" x="600" y="250" width="140" height="50" rx="25" />
      <text class="xd-s-mono" x="670" y="280" text-anchor="middle">Error</text>

      <line class="xd-s-line is-brand" x1="170" y1="175" x2="316" y2="175" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-sub" x="243" y="168" text-anchor="middle">到期，节点抢占</text>

      <line class="xd-s-line" x1="320" y1="197" x2="174" y2="197" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="245" y="215" text-anchor="middle">有下一次</text>
      <text class="xd-s-sub" x="245" y="231" text-anchor="middle">（间隔计划在运行结束后）</text>

      <path class="xd-s-line is-dash" d="M360,160 C330,115 205,115 160,156" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="262" y="118" text-anchor="middle">节点失联，领导者放回</text>

      <path class="xd-s-line" d="M460,170 C520,150 545,110 596,98" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="525" y="135" text-anchor="middle">没有下一次</text>

      <path class="xd-s-line" d="M460,200 C520,220 545,260 596,272" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="530" y="226" text-anchor="middle">作业类型未登记</text>

      <line class="xd-s-line" x1="390" y1="210" x2="390" y2="276" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="382" y="248" text-anchor="end">不允许并发且上一次未结束</text>

      <path class="xd-s-line" d="M320,305 C220,305 120,280 105,214" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="200" y="318" text-anchor="middle">上一次结束</text>

      <line class="xd-s-line" x1="80" y1="160" x2="80" y2="74" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="74" y="122" text-anchor="end">Pause</text>
      <line class="xd-s-line" x1="120" y1="70" x2="120" y2="156" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="126" y="122">Resume</text>

      <text class="xd-s-sub" x="190" y="40">Waiting、Acquired、Blocked 都能暂停</text>
      <text class="xd-s-sub" x="190" y="58">恢复时没有下一次即 Complete</text>
      <text class="xd-s-sub" x="670" y="140" text-anchor="middle">一次性已运行 · 次数用尽</text>
      <text class="xd-s-sub" x="670" y="156" text-anchor="middle">过了 EndAt</text>
      <text class="xd-s-sub" x="670" y="320" text-anchor="middle">原因见状态里的 Error</text>
      <text class="xd-s-sub" x="670" y="338" text-anchor="middle">重新登记后回到 Waiting</text>
    </svg>
  </XdFigure>
</template>
