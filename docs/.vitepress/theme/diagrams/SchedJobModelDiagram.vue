<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="作业描述做什么，触发器描述什么时候做；每次到期、手动触发、重试或失联恢复都产生一次运行并写进历史" :min-width="820">
    <div class="xd-row is-top">
      <div class="xd-box is-brand is-left">
        <span class="xd-title">作业 JobDefinition</span>
        <span class="xd-sub">名字 · 作业类型（<code>IJob</code>）</span>
        <span class="xd-sub">Data · AllowConcurrent</span>
        <span class="xd-sub">RunOnEveryInstance</span>
        <span class="xd-sub">Retry · Timeout</span>
        <span class="xd-sub">RequestsRecovery</span>
      </div>
      <span class="xd-arrow" />
      <div class="xd-group">
        <span class="xd-group-label">触发器（0 到多个）</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title">workdays</span>
            <span class="xd-sub">cron · 时区 · 日历</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">month-end</span>
            <span class="xd-sub">Data · Priority · MisfirePolicy</span>
          </div>
          <div class="xd-box is-muted is-left">
            <span class="xd-title">retry- / recovery-</span>
            <span class="xd-sub">引擎写入的一次性触发器</span>
          </div>
        </div>
      </div>
      <div class="xd-col is-center">
        <span class="xd-arrow-label">到期</span>
        <span class="xd-arrow" />
        <span class="xd-arrow-label">TriggerAsync / EnqueueAsync</span>
      </div>
      <div class="xd-box is-left">
        <span class="xd-title">运行 JobRun</span>
        <span class="xd-sub">Trigger：Schedule · Manual</span>
        <span class="xd-sub">Retry · Recovery</span>
        <span class="xd-sub">Attempt · RetryOf · Data</span>
        <span class="xd-sub">新的作用域 + 完整管道</span>
      </div>
      <span class="xd-arrow" />
      <div class="xd-box is-left">
        <span class="xd-title">历史 JobRunRecord</span>
        <span class="xd-sub">Running →</span>
        <span class="xd-sub">Succeeded · Failed</span>
        <span class="xd-sub">Canceled · Lost</span>
      </div>
    </div>
  </XdFigure>
</template>
