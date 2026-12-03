<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { x: 110, title: "实例 A", sub: "MessageTranslationStore" },
  { x: 290, title: "数据库", sub: "MessageTranslation 表" },
  { x: 470, title: "ICache", sub: "版本戳 localization:translations:version" },
  { x: 650, title: "实例 B", sub: "MessageTranslationLoader" },
];
</script>

<template>
  <XdFigure caption="翻译在数据库里，跨实例只传一个版本戳：写入提交后换版本戳，各实例按核对间隔发现变化就整份重新加载，周期刷新兜底" :min-width="780">
    <svg class="xd-svg" width="760" height="430" viewBox="0 0 760 430" role="img" aria-label="数据库翻译的多实例同步">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <g v-for="lane in lanes" :key="lane.title">
        <rect class="xd-s-box" :x="lane.x - 84" y="8" width="168" height="44" rx="6" />
        <text class="xd-s-title" :x="lane.x" y="27" text-anchor="middle">{{ lane.title }}</text>
        <text class="xd-s-sub" :x="lane.x" y="44" text-anchor="middle">{{ lane.sub }}</text>
        <line class="xd-s-line is-dash" :x1="lane.x" y1="52" :x2="lane.x" y2="420" />
      </g>

      <line class="xd-s-line" x1="110" y1="88" x2="286" y2="88" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="200" y="82" text-anchor="middle">UpsertAsync / RemoveAsync</text>
      <text class="xd-s-sub" x="200" y="104" text-anchor="middle">调用的事务内</text>

      <line class="xd-s-line" x1="110" y1="140" x2="286" y2="140" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="200" y="134" text-anchor="middle">调用提交</text>

      <line class="xd-s-line is-brand" x1="110" y1="180" x2="466" y2="180" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-text" x="290" y="174" text-anchor="middle">作用域释放：PublishChangeAsync 换版本戳</text>
      <text class="xd-s-sub" x="110" y="200" text-anchor="middle">本实例立即重新加载</text>

      <line class="xd-s-line" x1="650" y1="236" x2="474" y2="236" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="560" y="230" text-anchor="middle">每 ChangeCheckInterval 读版本戳</text>
      <text class="xd-s-sub" x="560" y="252" text-anchor="middle">两级缓存下是本机一级命中</text>

      <line class="xd-s-line is-dash" x1="470" y1="282" x2="646" y2="282" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="560" y="276" text-anchor="middle">与上次不同</text>

      <line class="xd-s-line is-brand" x1="650" y1="320" x2="294" y2="320" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-text" x="470" y="314" text-anchor="middle">整份读取，替换进程内快照</text>
      <text class="xd-s-sub" x="470" y="336" text-anchor="middle">失败保留上一份快照，健康项 Degraded</text>

      <rect class="xd-s-group" x="20" y="358" width="720" height="52" rx="6" />
      <text class="xd-s-text" x="380" y="380" text-anchor="middle">兜底：每 RefreshInterval 周期刷新一次</text>
      <text class="xd-s-sub" x="380" y="398" text-anchor="middle">绕过 Store 直接改表、版本戳丢失、缓存后端故障时靠它收敛</text>
    </svg>
  </XdFigure>
</template>
