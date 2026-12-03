<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { x: 110, title: "实例 A", sub: "HybridObjectCache" },
  { x: 380, title: "Redis", sub: "L2 · <KeyPrefix>__changes" },
  { x: 650, title: "实例 B", sub: "HybridObjectCache" },
];
</script>

<template>
  <XdFigure caption="跨实例失效与回填赛跑：实例 A 写入后经 Redis 频道通知实例 B 删掉 L1；B 在途读回的旧值晚于通知到达，失效轮次已变，所以不回填" :min-width="780">
    <svg class="xd-svg" width="760" height="470" viewBox="0 0 760 470" role="img" aria-label="两级缓存跨实例失效的时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <g v-for="lane in lanes" :key="lane.title">
        <rect class="xd-s-box" :x="lane.x - 95" y="8" width="190" height="44" rx="6" />
        <text class="xd-s-title" :x="lane.x" y="27" text-anchor="middle">{{ lane.title }}</text>
        <text class="xd-s-sub" :x="lane.x" y="44" text-anchor="middle">{{ lane.sub }}</text>
        <line class="xd-s-line is-dash" :x1="lane.x" y1="52" :x2="lane.x" y2="460" />
      </g>

      <rect class="xd-s-plain" x="545" y="72" width="210" height="40" rx="6" />
      <text class="xd-s-text" x="650" y="89" text-anchor="middle">GetAsync(k)：L1 未命中</text>
      <text class="xd-s-sub" x="650" y="105" text-anchor="middle">记下条带轮次 e</text>

      <line class="xd-s-line" x1="650" y1="134" x2="384" y2="134" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="515" y="128" text-anchor="middle">GET k</text>

      <line class="xd-s-line is-dash" x1="380" y1="150" x2="646" y2="342" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="430" y="196">旧值（还在路上）</text>

      <line class="xd-s-line is-brand" x1="110" y1="176" x2="376" y2="176" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="245" y="170" text-anchor="middle">SetAsync(k)：SET 新值</text>
      <rect class="xd-s-plain" x="15" y="196" width="190" height="40" rx="6" />
      <text class="xd-s-text" x="110" y="213" text-anchor="middle">写 L1</text>
      <text class="xd-s-sub" x="110" y="229" text-anchor="middle">同步通知本实例订阅者</text>

      <line class="xd-s-line is-brand" x1="380" y1="262" x2="646" y2="262" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="515" y="256" text-anchor="middle">PUBLISH __changes { k }</text>
      <text class="xd-s-sub" x="515" y="278" text-anchor="middle">发后不等，带来源标识，不回送 A</text>

      <rect class="xd-s-brand" x="545" y="290" width="210" height="40" rx="6" />
      <text class="xd-s-text" x="650" y="307" text-anchor="middle">删 L1 的 k</text>
      <text class="xd-s-sub" x="650" y="323" text-anchor="middle">条带轮次 e → e + 1</text>

      <rect class="xd-s-brand" x="545" y="352" width="210" height="40" rx="6" />
      <text class="xd-s-text" x="650" y="369" text-anchor="middle">旧值到达：轮次已变</text>
      <text class="xd-s-sub" x="650" y="385" text-anchor="middle">返回给调用方，但不回填 L1</text>

      <text class="xd-s-accent" x="380" y="424" text-anchor="middle">通知丢失（断线）或 L2 没有变更通知：L1 的旧值最长留 LocalTimeToLive</text>
      <text class="xd-s-sub" x="380" y="446" text-anchor="middle">按前缀删除让全部条带的轮次加一；同条带的无关失效只会多读一次 L2</text>
    </svg>
  </XdFigure>
</template>
