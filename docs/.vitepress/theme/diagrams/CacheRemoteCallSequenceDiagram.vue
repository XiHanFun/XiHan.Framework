<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { x: 100, title: "调用方", sub: "锁、缓存、幂等" },
  { x: 330, title: "RemoteCacheStore", sub: "宿主进程" },
  { x: 560, title: "代理操作", sub: "Plugins.OutOfProcess" },
  { x: 720, title: "插件", sub: "任意语言" },
];
</script>

<template>
  <XdFigure caption="一次 TryAddAsync 经远程 Provider 的往返：键与选项先在 .NET 侧核对，再编成操作集的 JSON；插件的缓存域错误原样传出，其余失败都是 CACHING_UNAVAILABLE_001" :min-width="820">
    <svg class="xd-svg" width="800" height="430" viewBox="0 0 800 430" role="img" aria-label="远程缓存操作的调用时序">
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
        <line class="xd-s-line is-dash" :x1="lane.x" y1="52" :x2="lane.x" y2="420" />
      </g>

      <line class="xd-s-line" x1="100" y1="88" x2="326" y2="88" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="215" y="82" text-anchor="middle">TryAddAsync(key, value, ttl)</text>

      <rect class="xd-s-plain" x="240" y="104" width="180" height="56" rx="6" />
      <text class="xd-s-text" x="330" y="122" text-anchor="middle">核对 CacheKey、选项</text>
      <text class="xd-s-sub" x="330" y="138" text-anchor="middle">键严格编成 UTF-8</text>
      <text class="xd-s-sub" x="330" y="154" text-anchor="middle">值编成 base64</text>

      <line class="xd-s-line is-brand" x1="330" y1="190" x2="556" y2="190" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="445" y="184" text-anchor="middle">ExecuteAsync（不经管道）</text>
      <line class="xd-s-line is-brand" x1="560" y1="216" x2="716" y2="216" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="640" y="210" text-anchor="middle">cache-entries.try-add</text>
      <text class="xd-s-mono" x="560" y="238" text-anchor="middle">{ key, value, ttlMs }</text>

      <line class="xd-s-line is-dash" x1="720" y1="270" x2="564" y2="270" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="640" y="264" text-anchor="middle">{ added: true }</text>
      <line class="xd-s-line is-dash" x1="560" y1="296" x2="334" y2="296" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="445" y="290" text-anchor="middle">按 TimeoutMilliseconds 截止</text>
      <line class="xd-s-line is-dash" x1="330" y1="322" x2="104" y2="322" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="215" y="316" text-anchor="middle">true</text>

      <text class="xd-s-accent" x="400" y="370" text-anchor="middle">插件返回 CACHING_*：原样成为 FrameworkException</text>
      <text class="xd-s-sub" x="400" y="394" text-anchor="middle">插件未加载、操作未登记、进程不可达、超时、响应违反协议：CACHING_UNAVAILABLE_001</text>
    </svg>
  </XdFigure>
</template>
