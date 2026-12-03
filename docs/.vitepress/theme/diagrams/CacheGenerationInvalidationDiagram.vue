<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { x: 90, title: "读取 R1", sub: "失效之前开始" },
  { x: 270, title: "写入方", sub: "调价、撤销授予" },
  { x: 470, title: "ICache", sub: "代数与条目" },
  { x: 670, title: "数据源", sub: "load" },
];
</script>

<template>
  <XdFigure caption="GenerationCache 按代数判定命中：读取在查源之前记下代数，失效换一个新代数；失效之前开始的读取写回的条目带着旧代数，之后的读取不把它当作命中" :min-width="780">
    <svg class="xd-svg" width="760" height="500" viewBox="0 0 760 500" role="img" aria-label="GenerationCache 失效与读取的时序">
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
        <line class="xd-s-line is-dash" :x1="lane.x" y1="52" :x2="lane.x" y2="490" />
      </g>

      <line class="xd-s-line" x1="90" y1="88" x2="466" y2="88" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="280" y="82" text-anchor="middle">读区代数、范围代数</text>
      <line class="xd-s-line is-dash" x1="470" y1="112" x2="94" y2="112" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="280" y="106" text-anchor="middle">g区 = A，g范围 = 1</text>

      <line class="xd-s-line" x1="90" y1="148" x2="666" y2="148" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="380" y="142" text-anchor="middle">条目未命中：查源（读到旧数据）</text>

      <line class="xd-s-line is-brand" x1="270" y1="196" x2="466" y2="196" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-text" x="368" y="190" text-anchor="middle">InvalidateAsync([范围])</text>
      <text class="xd-s-mono" x="368" y="214" text-anchor="middle">g范围 = 2（新的随机令牌）</text>

      <line class="xd-s-line is-dash" x1="670" y1="250" x2="94" y2="250" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="380" y="244" text-anchor="middle">旧数据</text>

      <line class="xd-s-line" x1="90" y1="286" x2="466" y2="286" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="280" y="280" text-anchor="middle">写回条目</text>
      <text class="xd-s-mono" x="280" y="304" text-anchor="middle">{ A, 1, 旧数据 }</text>

      <rect class="xd-s-group" x="20" y="330" width="720" height="150" rx="8" />
      <text class="xd-s-sub" x="34" y="350">失效之后开始的读取 R2</text>
      <line class="xd-s-line" x1="90" y1="380" x2="466" y2="380" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="280" y="374" text-anchor="middle">读代数：g区 = A，g范围 = 2</text>
      <rect class="xd-s-brand" x="380" y="394" width="180" height="40" rx="6" />
      <text class="xd-s-text" x="470" y="411" text-anchor="middle">条目带的是 { A, 1 }</text>
      <text class="xd-s-sub" x="470" y="427" text-anchor="middle">与当前代数不符：不算命中</text>
      <line class="xd-s-line" x1="90" y1="462" x2="666" y2="462" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="380" y="456" text-anchor="middle">重新查源，写回 { A, 2, 新数据 }</text>
    </svg>
  </XdFigure>
</template>
