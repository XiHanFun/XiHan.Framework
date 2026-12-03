<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;
</script>

<template>
  <XdFigure caption="两个 Pod 经 API Server 争同一个 Lease：持有者每个轮询周期续约，正常停止时清空持有者，另一个 Pod 下一个周期接管" :min-width="800">
    <svg class="xd-svg" width="780" height="470" viewBox="0 0 780 470" role="img" aria-label="Kubernetes Lease 选举时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <rect class="xd-s-brand" x="40" y="14" width="140" height="44" rx="6" />
      <text class="xd-s-title" x="110" y="34" text-anchor="middle">Pod A</text>
      <text class="xd-s-sub" x="110" y="50" text-anchor="middle">KubernetesLeaderElection</text>

      <rect class="xd-s-box" x="300" y="14" width="180" height="44" rx="6" />
      <text class="xd-s-title" x="390" y="34" text-anchor="middle">API Server</text>
      <text class="xd-s-sub" x="390" y="50" text-anchor="middle">Lease orders-scheduler</text>

      <rect class="xd-s-box" x="600" y="14" width="140" height="44" rx="6" />
      <text class="xd-s-title" x="670" y="34" text-anchor="middle">Pod B</text>
      <text class="xd-s-sub" x="670" y="50" text-anchor="middle">KubernetesLeaderElection</text>

      <line class="xd-s-line is-dash" x1="110" y1="58" x2="110" y2="460" />
      <line class="xd-s-line is-dash" x1="390" y1="58" x2="390" y2="460" />
      <line class="xd-s-line is-dash" x1="670" y1="58" x2="670" y2="460" />

      <line class="xd-s-line is-brand" x1="110" y1="96" x2="386" y2="96" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="250" y="90" text-anchor="middle">POST Lease（不存在就创建）</text>
      <text class="xd-s-sub" x="398" y="100">holderIdentity = A</text>

      <line class="xd-s-line" x1="670" y1="140" x2="394" y2="140" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="530" y="134" text-anchor="middle">GET Lease</text>
      <line class="xd-s-line is-dash" x1="390" y1="164" x2="666" y2="164" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="530" y="158" text-anchor="middle">A 持有、未过期 → SCHEDULING_CONFLICT_002</text>

      <line class="xd-s-line" x1="110" y1="208" x2="386" y2="208" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="250" y="202" text-anchor="middle">PUT renewTime（每个周期）</text>
      <text class="xd-s-sub" x="250" y="226" text-anchor="middle">按 resourceVersion，409 视为被占用</text>

      <rect class="xd-s-group" x="24" y="246" width="732" height="96" rx="8" />
      <text class="xd-s-sub" x="36" y="264">A 正常停止或开始排空</text>
      <line class="xd-s-line" x1="110" y1="290" x2="386" y2="290" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="250" y="284" text-anchor="middle">PUT holderIdentity = 空</text>
      <line class="xd-s-line is-brand" x1="670" y1="326" x2="394" y2="326" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="530" y="320" text-anchor="middle">PUT 接管（下一个周期）</text>
      <text class="xd-s-sub" x="398" y="340">holderIdentity = B，leaseTransitions + 1</text>

      <rect class="xd-s-group" x="24" y="356" width="732" height="96" rx="8" />
      <text class="xd-s-sub" x="36" y="374">A 被强制杀掉</text>
      <text class="xd-s-sub" x="250" y="404" text-anchor="middle">没有释放，Lease 仍写着 A</text>
      <line class="xd-s-line is-brand" x1="670" y1="430" x2="394" y2="430" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="530" y="424" text-anchor="middle">PUT 接管</text>
      <text class="xd-s-sub" x="530" y="446" text-anchor="middle">要等 renewTime + leaseDurationSeconds 过去</text>
    </svg>
  </XdFigure>
</template>
