<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;
</script>

<template>
  <XdFigure caption="远程配置源的时序：构建配置时同步取一次，之后带已知版本轮询，版本变了才整体替换并触发重载" :min-width="780">
    <svg class="xd-svg" width="760" height="470" viewBox="0 0 760 470" role="img" aria-label="远程配置加载与轮询时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <!-- 参与者 -->
      <rect class="xd-s-box" x="20" y="10" width="150" height="40" rx="6" />
      <text class="xd-s-title" x="95" y="35" text-anchor="middle">配置构建 / 应用</text>
      <rect class="xd-s-brand" x="215" y="10" width="190" height="40" rx="6" />
      <text class="xd-s-title" x="310" y="35" text-anchor="middle">远程配置源 Provider</text>
      <rect class="xd-s-box" x="450" y="10" width="170" height="40" rx="6" />
      <text class="xd-s-mono" x="535" y="35" text-anchor="middle">IRemoteConfigurationClient</text>
      <rect class="xd-s-box" x="650" y="10" width="100" height="40" rx="6" />
      <text class="xd-s-title" x="700" y="35" text-anchor="middle">配置中心</text>

      <!-- 生命线 -->
      <line class="xd-s-line is-dash" x1="95" y1="50" x2="95" y2="455" />
      <line class="xd-s-line is-dash" x1="310" y1="50" x2="310" y2="455" />
      <line class="xd-s-line is-dash" x1="535" y1="50" x2="535" y2="455" />
      <line class="xd-s-line is-dash" x1="700" y1="50" x2="700" y2="455" />

      <!-- 首次加载 -->
      <text class="xd-s-accent" x="20" y="74">首次加载（同步）</text>
      <line class="xd-s-line" x1="95" y1="92" x2="306" y2="92" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="200" y="86" text-anchor="middle">Load()</text>
      <line class="xd-s-line" x1="310" y1="120" x2="531" y2="120" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="422" y="114" text-anchor="middle">FetchAsync(ns, null)</text>
      <line class="xd-s-line" x1="535" y1="144" x2="696" y2="144" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="617" y="138" text-anchor="middle">取整份文档</text>
      <line class="xd-s-line is-dash" x1="700" y1="166" x2="539" y2="166" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="617" y="160" text-anchor="middle">内容与版本</text>
      <line class="xd-s-line is-dash" x1="535" y1="192" x2="314" y2="192" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="422" y="186" text-anchor="middle">文档 v1</text>
      <line class="xd-s-line is-dash" x1="310" y1="218" x2="99" y2="218" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="200" y="212" text-anchor="middle">数据就绪，构建返回</text>
      <text class="xd-s-sub" x="320" y="240">受 LoadTimeout 约束</text>

      <!-- 轮询 -->
      <rect class="xd-s-group" x="205" y="255" width="420" height="150" rx="6" />
      <text class="xd-s-accent" x="215" y="273">每隔 PollInterval</text>
      <line class="xd-s-line" x1="310" y1="292" x2="531" y2="292" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="422" y="286" text-anchor="middle">FetchAsync(ns, v1)</text>
      <line class="xd-s-line is-dash" x1="535" y1="316" x2="314" y2="316" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="422" y="310" text-anchor="middle">无值：没有变化</text>
      <line class="xd-s-line" x1="310" y1="346" x2="531" y2="346" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="422" y="340" text-anchor="middle">FetchAsync(ns, v1)</text>
      <line class="xd-s-line is-dash is-brand" x1="535" y1="370" x2="314" y2="370" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="422" y="364" text-anchor="middle">文档 v2</text>
      <text class="xd-s-sub" x="320" y="395">整体替换数据</text>

      <!-- 重载 -->
      <line class="xd-s-line is-brand" x1="310" y1="426" x2="99" y2="426" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-sub" x="200" y="420" text-anchor="middle">重载令牌</text>
      <text class="xd-s-mono" x="20" y="450">IOptionsMonitor 换新值</text>
    </svg>
  </XdFigure>
</template>
