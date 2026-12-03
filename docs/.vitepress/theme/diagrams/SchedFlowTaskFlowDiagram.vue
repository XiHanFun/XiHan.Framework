<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="用户任务节点：解析指派人，为每人建一个任务书签；任务服务的操作改变谁在处理，完成策略决定节点何时以哪个结果流出" :min-width="920">
    <div class="xd-row is-top">
      <div class="xd-col">
        <div class="xd-box is-brand is-left">
          <span class="xd-title">UserTask 节点挂起</span>
          <span class="xd-sub">Assignees · AssigneesExpression</span>
          <span class="xd-sub">AssigneeRules（User · Starter · Expression · 自定义）</span>
          <span class="xd-sub">合并去重 → ExcludeStarter</span>
        </div>
        <div class="xd-box is-muted is-left">
          <span class="xd-title">没有指派人</span>
          <span class="xd-sub">EmptyAssigneeStrategy：Fault · AutoApprove</span>
          <span class="xd-sub">AutoReject · Fallback</span>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-group">
        <span class="xd-group-label">每个指派人一个任务书签（任务 ID = 书签 ID）</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title">改变谁在处理</span>
            <span class="xd-sub">ClaimAsync / ReleaseAsync（Any）</span>
            <span class="xd-sub">TransferAsync · AddAssigneesAsync</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">不改变状态</span>
            <span class="xd-sub">UrgeAsync → workflow.task.urged</span>
            <span class="xd-sub">ReminderAfterSeconds → workflow.task.reminder</span>
            <span class="xd-sub">DueAt / DueAfterSeconds 只写进任务视图</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">ReturnAsync</span>
            <span class="xd-sub">跳回上一个已完成的用户任务节点</span>
          </div>
        </div>
      </div>
      <div class="xd-col is-center">
        <span class="xd-arrow-label">CompleteAsync</span>
        <span class="xd-arrow" />
        <span class="xd-arrow-label">节点 Timeout 到期</span>
      </div>
      <div class="xd-col">
        <div class="xd-box is-left">
          <span class="xd-title">CompletionPolicy</span>
          <span class="xd-sub">Any：任一人的结果即节点结果</span>
          <span class="xd-sub">All：通过人数达到 ApprovalThreshold</span>
          <span class="xd-sub">Sequential：依次逐个审批</span>
        </div>
        <div class="xd-box is-brand is-left">
          <span class="xd-title">节点以结果标签流出</span>
          <span class="xd-sub">approved · rejected · timeout · 自定义</span>
          <span class="xd-sub">写进变量 outcome，出边按它选</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
