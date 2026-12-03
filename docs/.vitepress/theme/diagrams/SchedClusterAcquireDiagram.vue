<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;
</script>

<template>
  <XdFigure caption="共享存储下两个节点竞争同一条到期触发器：抢占与占用都是存储里的原子操作，失联节点的运行由领导者收回" :min-width="820">
    <svg class="xd-svg" width="800" height="600" viewBox="0 0 800 600" role="img" aria-label="多节点抢占时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <rect class="xd-s-brand" x="40" y="14" width="140" height="44" rx="6" />
      <text class="xd-s-title" x="110" y="34" text-anchor="middle">节点 A</text>
      <text class="xd-s-sub" x="110" y="50" text-anchor="middle">JobSchedulerEngine</text>

      <rect class="xd-s-box" x="330" y="14" width="180" height="44" rx="6" />
      <text class="xd-s-title" x="420" y="34" text-anchor="middle">共享存储</text>
      <text class="xd-s-sub" x="420" y="50" text-anchor="middle">DatabaseJobStore（IsShared）</text>

      <rect class="xd-s-box" x="630" y="14" width="140" height="44" rx="6" />
      <text class="xd-s-title" x="700" y="34" text-anchor="middle">节点 B</text>
      <text class="xd-s-sub" x="700" y="50" text-anchor="middle">JobSchedulerEngine</text>

      <line class="xd-s-line is-dash" x1="110" y1="58" x2="110" y2="590" />
      <line class="xd-s-line is-dash" x1="420" y1="58" x2="420" y2="590" />
      <line class="xd-s-line is-dash" x1="700" y1="58" x2="700" y2="590" />

      <line class="xd-s-line" x1="110" y1="92" x2="416" y2="92" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="265" y="86" text-anchor="middle">HeartbeatAsync(A)</text>
      <line class="xd-s-line" x1="700" y1="92" x2="424" y2="92" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="560" y="86" text-anchor="middle">HeartbeatAsync(B)</text>

      <line class="xd-s-line" x1="110" y1="130" x2="416" y2="130" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="265" y="124" text-anchor="middle">TryAcquireAsync(scheduling.jobs)</text>
      <line class="xd-s-line is-dash" x1="420" y1="154" x2="114" y2="154" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="265" y="148" text-anchor="middle">租约给 A：A 是领导者</text>

      <line class="xd-s-line is-brand" x1="110" y1="200" x2="416" y2="200" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="265" y="194" text-anchor="middle">AcquireDueAsync(now, 名额, A)</text>
      <line class="xd-s-line is-dash" x1="420" y1="224" x2="114" y2="224" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="265" y="218" text-anchor="middle">[T1]：Waiting → Acquired(A)</text>

      <line class="xd-s-line" x1="700" y1="250" x2="424" y2="250" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="560" y="244" text-anchor="middle">AcquireDueAsync(now, 名额, B)</text>
      <line class="xd-s-line is-dash" x1="420" y1="274" x2="696" y2="274" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="560" y="268" text-anchor="middle">[]：T1 已不是 Waiting</text>

      <line class="xd-s-line is-brand" x1="110" y1="314" x2="416" y2="314" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="265" y="308" text-anchor="middle">TryBeginRunAsync(run, exclusive)</text>
      <line class="xd-s-line is-dash" x1="420" y1="338" x2="114" y2="338" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="265" y="332" text-anchor="middle">true：占用作业的 ActiveRunId</text>

      <rect class="xd-s-brand" x="40" y="352" width="140" height="44" rx="6" />
      <text class="xd-s-text" x="110" y="372" text-anchor="middle">后台运行 IJob</text>
      <text class="xd-s-sub" x="110" y="388" text-anchor="middle">新作用域 + 完整管道</text>

      <line class="xd-s-line" x1="110" y1="420" x2="416" y2="420" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="265" y="414" text-anchor="middle">CompleteRunAsync(run)</text>
      <text class="xd-s-sub" x="430" y="424">释放占用，该作业 Blocked 的触发器回到 Waiting</text>

      <rect class="xd-s-group" x="24" y="448" width="760" height="138" rx="8" />
      <text class="xd-s-sub" x="36" y="466">领导者维护（每 HousekeepingIntervalSeconds）</text>
      <line class="xd-s-line" x1="110" y1="492" x2="416" y2="492" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="265" y="486" text-anchor="middle">ListNodesAsync()</text>
      <line class="xd-s-line is-dash" x1="420" y1="514" x2="114" y2="514" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="265" y="508" text-anchor="middle">B 的心跳超过 NodeTimeoutSeconds</text>
      <line class="xd-s-line is-brand" x1="110" y1="546" x2="416" y2="546" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="265" y="540" text-anchor="middle">RecoverNodesAsync([B], now)</text>
      <text class="xd-s-sub" x="430" y="540">B 的运行记为 Lost、释放占用</text>
      <text class="xd-s-sub" x="430" y="558">B 抢占或阻塞的触发器放回 Waiting</text>
      <text class="xd-s-sub" x="430" y="576">RequestsRecovery 的作业入队 recovery- 触发器</text>
    </svg>
  </XdFigure>
</template>
