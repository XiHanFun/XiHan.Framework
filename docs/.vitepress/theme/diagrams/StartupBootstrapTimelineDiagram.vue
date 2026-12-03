<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { x: 90, title: "Program.cs", sub: "宿主构建器" },
  { x: 300, title: "AppBuilder", sub: "装配期" },
  { x: 510, title: "宿主 IHost", sub: "容器与宿主服务" },
  { x: 700, title: "App", sub: "内核运行期" },
];
</script>

<template>
  <XdFigure caption="AddXiHan 的回调与 Build 在宿主构建容器之前完成；特性在宿主的 StartingAsync 里按拓扑顺序启动，在 StoppedAsync 里逆序停止" :min-width="800">
    <svg class="xd-svg" width="790" height="560" viewBox="0 0 790 560" role="img" aria-label="装配与启动时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <g v-for="lane in lanes" :key="lane.title">
        <rect class="xd-s-box" :x="lane.x - 80" y="8" width="160" height="44" rx="6" />
        <text class="xd-s-title" :x="lane.x" y="27" text-anchor="middle">{{ lane.title }}</text>
        <text class="xd-s-sub" :x="lane.x" y="44" text-anchor="middle">{{ lane.sub }}</text>
        <line class="xd-s-line is-dash" :x1="lane.x" y1="52" :x2="lane.x" y2="550" />
      </g>

      <line class="xd-s-line is-brand" x1="90" y1="86" x2="296" y2="86" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="195" y="80" text-anchor="middle">AddXiHan(xihan =&gt; …)</text>
      <text class="xd-s-sub" x="195" y="102" text-anchor="middle">UseFeature · UseProvider · UseOptions</text>

      <rect class="xd-s-brand" x="215" y="118" width="170" height="104" rx="6" />
      <text class="xd-s-title" x="300" y="138" text-anchor="middle">Build()</text>
      <text class="xd-s-sub" x="300" y="158" text-anchor="middle">校验清单 · 求解图谱</text>
      <text class="xd-s-sub" x="300" y="176" text-anchor="middle">解析资源绑定</text>
      <text class="xd-s-sub" x="300" y="194" text-anchor="middle">按拓扑顺序 Configure</text>
      <text class="xd-s-sub" x="300" y="212" text-anchor="middle">注册 App 与宿主服务</text>

      <line class="xd-s-line" x1="90" y1="250" x2="506" y2="250" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="300" y="244" text-anchor="middle">builder.Build()</text>
      <text class="xd-s-sub" x="300" y="266" text-anchor="middle">构建容器，App 成为单例</text>

      <line class="xd-s-line" x1="90" y1="296" x2="506" y2="296" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="300" y="290" text-anchor="middle">Run / RunXiHanCommandLineAsync</text>

      <line class="xd-s-line is-brand" x1="510" y1="330" x2="696" y2="330" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="603" y="324" text-anchor="middle">StartingAsync</text>
      <text class="xd-s-sub" x="603" y="346" text-anchor="middle">Banner → 图谱与管道日志</text>
      <text class="xd-s-sub" x="603" y="362" text-anchor="middle">启动核对 → 逐个启动特性</text>

      <rect class="xd-s-plain" x="430" y="380" width="160" height="40" rx="6" />
      <text class="xd-s-text" x="510" y="398" text-anchor="middle">其他宿主服务</text>
      <text class="xd-s-sub" x="510" y="413" text-anchor="middle">StartAsync · Kestrel 监听</text>

      <line class="xd-s-line is-brand" x1="90" y1="452" x2="696" y2="452" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="400" y="446" text-anchor="middle">请求 · 命令 · 消息 · 作业 → InvokeAsync</text>

      <line class="xd-s-line" x1="510" y1="502" x2="696" y2="502" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="603" y="496" text-anchor="middle">StoppedAsync</text>
      <text class="xd-s-sub" x="603" y="518" text-anchor="middle">其他宿主服务停下之后</text>
      <text class="xd-s-sub" x="603" y="534" text-anchor="middle">逆拓扑顺序停止特性</text>
    </svg>
  </XdFigure>
</template>
