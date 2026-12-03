<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="实例、书签随调用方的工作单元提交；租约行在自己的工作单元里立即提交，别的节点马上看得见，实例锁持有到业务事务结束之后才释放" :min-width="900">
    <div class="xd-col">
      <div class="xd-row is-top">
        <div class="xd-group xd-fill">
          <span class="xd-group-label">节点 B：审批请求落到这里</span>
          <div class="xd-row">
            <div class="xd-box is-left">
              <span class="xd-title">1 取实例锁</span>
              <span class="xd-sub">插入租约行，自己提交</span>
              <span class="xd-sub">被占用就退避重试，超时 WORKFLOW_TIMEOUT_001</span>
            </div>
            <span class="xd-arrow" />
            <div class="xd-box is-brand is-left">
              <span class="xd-title">2 在调用方的工作单元里</span>
              <span class="xd-sub">读实例 → 完成任务 → 写实例、节点实例、书签</span>
            </div>
            <span class="xd-arrow" />
            <div class="xd-box is-left">
              <span class="xd-title">3 业务提交或回滚</span>
              <span class="xd-sub">服务作用域结束后删自己的租约行</span>
            </div>
          </div>
        </div>
        <div class="xd-group">
          <span class="xd-group-label">节点 A</span>
          <div class="xd-col">
            <span class="xd-tag is-brand">持有 workflow.poller 租约</span>
            <span class="xd-tag">逐个分区取到期书签</span>
            <span class="xd-tag">恢复每条前同样先取实例锁</span>
          </div>
        </div>
      </div>
      <div class="xd-row is-top">
        <div class="xd-group xd-fill">
          <span class="xd-group-label">平台库</span>
          <div class="xd-row">
            <span class="xd-tag is-brand">WorkflowLockRecord：实例 ID 或 workflow.poller · Holder · ExpiresAt</span>
            <span class="xd-tag">Platform* 四张表</span>
          </div>
          <span class="xd-note">SQLite 上租约表放到 LockConnection 指向的另一个库文件</span>
        </div>
        <div class="xd-group xd-fill">
          <span class="xd-group-label">租户库（或共享库按 TenantId）</span>
          <div class="xd-row">
            <span class="xd-tag">定义 · 实例 · 节点实例 · 书签</span>
          </div>
          <span class="xd-note">有独立库的租户落它自己的连接</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
