<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { x: 110, title: "kubelet 与控制面", sub: "端点控制器 · 容器运行时" },
  { x: 330, title: ".NET 通用主机", sub: "Kestrel · 普通宿主服务" },
  { x: 560, title: "内核", sub: "特性按逆拓扑序停止" },
  { x: 770, title: "API Server", sub: "Lease 对象" },
];
</script>

<template>
  <XdFigure caption="删除 Pod 时的有序停机：Kestrel 与普通宿主服务先停，内核再按与启动相反的顺序逐个让特性收尾，应用一离开服务状态，调度引擎就释放 Lease；kubelet 在 graceSeconds + 5 秒后才会强杀" :min-width="880">
    <svg class="xd-svg" width="860" height="580" viewBox="0 0 860 580" role="img" aria-label="Kubernetes 删除 Pod 时应用的有序停机时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <g v-for="lane in lanes" :key="lane.title">
        <rect class="xd-s-box" :x="lane.x - 90" y="8" width="180" height="44" rx="6" />
        <text class="xd-s-title" :x="lane.x" y="27" text-anchor="middle">{{ lane.title }}</text>
        <text class="xd-s-sub" :x="lane.x" y="44" text-anchor="middle">{{ lane.sub }}</text>
        <line class="xd-s-line is-dash" :x1="lane.x" y1="52" :x2="lane.x" y2="570" />
      </g>

      <text class="xd-s-text" x="110" y="80" text-anchor="middle">删除 Pod</text>
      <text class="xd-s-sub" x="110" y="96" text-anchor="middle">同时从 Service 端点摘除</text>

      <line class="xd-s-line is-brand" x1="110" y1="118" x2="326" y2="118" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="220" y="112" text-anchor="middle">SIGTERM</text>

      <text class="xd-s-text" x="330" y="146" text-anchor="middle">停止应用：Kestrel 不再接新连接、</text>
      <text class="xd-s-text" x="330" y="164" text-anchor="middle">等在途请求；其他宿主服务 StopAsync</text>

      <line class="xd-s-line" x1="330" y1="196" x2="556" y2="196" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="445" y="190" text-anchor="middle">StoppedAsync</text>

      <rect class="xd-s-group" x="440" y="214" width="240" height="132" rx="6" />
      <text class="xd-s-text" x="560" y="236" text-anchor="middle">对每个特性（依赖者先停）：</text>
      <text class="xd-s-text" x="560" y="256" text-anchor="middle">进入 Draining</text>
      <text class="xd-s-text" x="560" y="276" text-anchor="middle">StopAsync，限时 StopTimeoutSeconds</text>
      <text class="xd-s-sub" x="560" y="296" text-anchor="middle">超时记 KERNEL_HOSTING_003，</text>
      <text class="xd-s-sub" x="560" y="312" text-anchor="middle">不影响其余特性继续停止</text>
      <text class="xd-s-accent" x="560" y="334" text-anchor="middle">成功则进入 Stopped</text>

      <text class="xd-s-text" x="560" y="368" text-anchor="middle">第一个特性进入 Draining，应用即离开服务状态；</text>
      <text class="xd-s-text" x="560" y="386" text-anchor="middle">调度引擎在下一个轮询周期：</text>
      <line class="xd-s-line is-brand" x1="560" y1="408" x2="766" y2="408" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-text" x="665" y="402" text-anchor="middle">释放 Lease</text>
      <text class="xd-s-sub" x="665" y="426" text-anchor="middle">清空 holderIdentity</text>
      <text class="xd-s-sub" x="770" y="446" text-anchor="middle">其他 Pod 下一次轮询即接管</text>
      <text class="xd-s-sub" x="560" y="462" text-anchor="middle">轮到调度特性停止时，等进行中的作业结束</text>

      <line class="xd-s-line is-dash" x1="330" y1="496" x2="114" y2="496" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="220" y="490" text-anchor="middle">进程退出</text>

      <line class="xd-s-line is-dash" x1="110" y1="538" x2="326" y2="538" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="220" y="532" text-anchor="middle">SIGKILL</text>
      <text class="xd-s-sub" x="220" y="556" text-anchor="middle">仅当 graceSeconds + 5 秒后仍未退出</text>
    </svg>
  </XdFigure>
</template>
