<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="节点失败后依次看重试策略、ContinueOnError，都没有才让实例故障；故障的实例由人重试或跳转" :min-width="900">
    <div class="xd-row is-top">
      <div class="xd-box is-brand is-left">
        <span class="xd-title">节点失败</span>
        <span class="xd-sub">活动返回失败的 Result</span>
        <span class="xd-sub">或抛出 → WORKFLOW_UNEXPECTED_001</span>
        <span class="xd-sub">或节点 Timeout 到期（用户任务除外）</span>
      </div>
      <span class="xd-arrow" />
      <div class="xd-col">
        <div class="xd-box is-left">
          <span class="xd-title">重试策略未用尽</span>
          <span class="xd-sub">插 Retry 书签，等 FirstDelay × BackoffFactor^(n−1)</span>
          <span class="xd-sub">实例保持 Running</span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">ContinueOnError</span>
          <span class="xd-sub">变量 lastError 写故障结构</span>
          <span class="xd-sub">以 outcome = error 流出</span>
        </div>
        <div class="xd-box is-brand is-left">
          <span class="xd-title">实例 Faulted</span>
          <span class="xd-sub">Fault · FaultNodeId · 删除全部书签</span>
          <span class="xd-sub">CompensateOnFault 时逆序补偿</span>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-col">
        <div class="xd-box is-left">
          <span class="xd-title">RetryAsync</span>
          <span class="xd-sub">从故障节点再执行一次</span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">JumpAsync</span>
          <span class="xd-sub">改走别的节点</span>
        </div>
        <div class="xd-box is-muted is-left">
          <span class="xd-title">CancelAsync · TerminateAsync</span>
          <span class="xd-sub">放弃；取消时按定义补偿</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
