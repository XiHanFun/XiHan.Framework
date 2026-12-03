<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { x: 90, title: "调用 A", sub: "先到" },
  { x: 260, title: "调用 B", sub: "同键、同类型" },
  { x: 470, title: "ICache", sub: "带在途表" },
  { x: 670, title: "数据源", sub: "工厂" },
];
</script>

<template>
  <XdFigure caption="同一个缓存实例上同键并发未命中只回源一次：先到的调用执行工厂，其余调用等它的结果；回源期间本实例改了这个键，结果就不再写回" :min-width="780">
    <svg class="xd-svg" width="760" height="470" viewBox="0 0 760 470" role="img" aria-label="GetOrCreateAsync 合并同键并发的时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <g v-for="lane in lanes" :key="lane.title">
        <rect class="xd-s-box" :x="lane.x - 75" y="8" width="150" height="44" rx="6" />
        <text class="xd-s-title" :x="lane.x" y="27" text-anchor="middle">{{ lane.title }}</text>
        <text class="xd-s-sub" :x="lane.x" y="44" text-anchor="middle">{{ lane.sub }}</text>
        <line class="xd-s-line is-dash" :x1="lane.x" y1="52" :x2="lane.x" y2="460" />
      </g>

      <line class="xd-s-line" x1="90" y1="90" x2="466" y2="90" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="280" y="84" text-anchor="middle">GetOrCreateAsync(k, factoryA)</text>

      <rect class="xd-s-brand" x="400" y="104" width="140" height="40" rx="6" />
      <text class="xd-s-text" x="470" y="121" text-anchor="middle">未命中</text>
      <text class="xd-s-sub" x="470" y="137" text-anchor="middle">登记 k 的在途回源</text>

      <line class="xd-s-line is-brand" x1="470" y1="170" x2="666" y2="170" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-text" x="570" y="164" text-anchor="middle">factoryA（A 的取消令牌）</text>

      <line class="xd-s-line" x1="260" y1="206" x2="466" y2="206" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="365" y="200" text-anchor="middle">GetOrCreateAsync(k, factoryB)</text>
      <text class="xd-s-sub" x="365" y="224" text-anchor="middle">未命中，k 有在途回源：等待，不执行 factoryB</text>

      <line class="xd-s-line is-dash" x1="670" y1="262" x2="474" y2="262" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="570" y="256" text-anchor="middle">值</text>

      <rect class="xd-s-brand" x="390" y="276" width="160" height="40" rx="6" />
      <text class="xd-s-text" x="470" y="293" text-anchor="middle">没有被取代就写入</text>
      <text class="xd-s-sub" x="470" y="309" text-anchor="middle">过期选项以 A 的为准</text>

      <line class="xd-s-line is-dash" x1="470" y1="344" x2="94" y2="344" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="280" y="338" text-anchor="middle">值</text>
      <line class="xd-s-line is-dash" x1="470" y1="372" x2="264" y2="372" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="365" y="366" text-anchor="middle">同一个值（或同一个异常）</text>

      <text class="xd-s-accent" x="380" y="414" text-anchor="middle">回源期间本实例 SetAsync / RemoveAsync 这个键：回源脱钩，结果不写回</text>
      <text class="xd-s-sub" x="380" y="436" text-anchor="middle">A 取消时工厂随之取消，等待者里先到的一个接手执行自己的工厂；合并不跨实例</text>
    </svg>
  </XdFigure>
</template>
