<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;
</script>

<template>
  <XdFigure caption="实例的状态（WorkflowInstanceStatus）：故障的实例可以重试或跳转回到运行中，完成、取消与终止是终态" :min-width="840">
    <svg class="xd-svg" width="820" height="400" viewBox="0 0 820 400" role="img" aria-label="实例状态机">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <text class="xd-s-mono" x="20" y="160">StartAsync</text>
      <line class="xd-s-line is-brand" x1="20" y1="176" x2="96" y2="176" :marker-end="`url(#${arrowBrand})`" />

      <rect class="xd-s-brand" x="100" y="152" width="140" height="48" rx="24" />
      <text class="xd-s-mono" x="170" y="181" text-anchor="middle">Running</text>

      <rect class="xd-s-box" x="100" y="320" width="140" height="48" rx="24" />
      <text class="xd-s-mono" x="170" y="349" text-anchor="middle">Suspended</text>

      <rect class="xd-s-box" x="380" y="20" width="140" height="48" rx="24" />
      <text class="xd-s-mono" x="450" y="49" text-anchor="middle">Completed</text>

      <rect class="xd-s-box" x="380" y="152" width="140" height="48" rx="24" />
      <text class="xd-s-mono" x="450" y="181" text-anchor="middle">Faulted</text>

      <rect class="xd-s-box" x="650" y="230" width="140" height="48" rx="24" />
      <text class="xd-s-mono" x="720" y="259" text-anchor="middle">Canceled</text>

      <rect class="xd-s-box" x="650" y="320" width="140" height="48" rx="24" />
      <text class="xd-s-mono" x="720" y="349" text-anchor="middle">Terminated</text>

      <line class="xd-s-line" x1="200" y1="152" x2="378" y2="52" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="230" y="86">走到 End / EndInstance</text>

      <line class="xd-s-line" x1="240" y1="168" x2="376" y2="168" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="248" y="160">节点失败且不重试</text>
      <line class="xd-s-line is-brand" x1="380" y1="188" x2="244" y2="188" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="250" y="210">RetryAsync · JumpAsync</text>

      <line class="xd-s-line" x1="150" y1="200" x2="150" y2="316" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="60" y="262">SuspendAsync</text>
      <line class="xd-s-line is-brand" x1="190" y1="320" x2="190" y2="204" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="198" y="262">ResumeInstancesAsync</text>

      <line class="xd-s-line is-dash" x1="520" y1="186" x2="646" y2="246" :marker-end="`url(#${arrow})`" />
      <line class="xd-s-line is-dash" x1="240" y1="344" x2="646" y2="254" :marker-end="`url(#${arrow})`" />
      <line class="xd-s-line is-dash" x1="240" y1="180" x2="646" y2="240" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="560" y="214">CancelAsync</text>

      <line class="xd-s-line is-dash" x1="240" y1="352" x2="646" y2="344" :marker-end="`url(#${arrow})`" />
      <line class="xd-s-line is-dash" x1="500" y1="200" x2="660" y2="320" :marker-end="`url(#${arrow})`" />
      <line class="xd-s-line is-dash" x1="230" y1="196" x2="646" y2="334" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="420" y="372">TerminateAsync · Terminate 节点</text>

      <text class="xd-s-sub" x="560" y="40">实例级超时到期：按 TimeoutAction</text>
      <text class="xd-s-sub" x="560" y="58">进 Faulted 或 Terminated</text>
      <text class="xd-s-sub" x="560" y="96">取消、终止：清掉未结束节点与全部书签，</text>
      <text class="xd-s-sub" x="560" y="114">级联到未结束的子实例；取消可补偿</text>
    </svg>
  </XdFigure>
</template>
