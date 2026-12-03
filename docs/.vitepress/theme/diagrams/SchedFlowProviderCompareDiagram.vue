<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="同一个「写申请并发起流程」的操作：内存实现的写入立即生效，业务回滚后流程还在；数据库实现的写入加入调用方的工作单元，随业务一起提交或回滚" :min-width="860">
    <div class="xd-row is-top">
      <div class="xd-group xd-fill">
        <span class="xd-group-label">Workflow.InMemory</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title">操作调用</span>
            <span class="xd-sub">写申请行 → StartAsync → 业务出错回滚</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-row">
            <span class="xd-tag">实例、书签写进进程内存表</span>
            <span class="xd-tag">进程内信号量当实例锁</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-muted is-left">
            <span class="xd-title"><span class="xd-bad">申请行回滚了，流程实例还在</span></span>
            <span class="xd-sub">重启后定义、实例、书签全部丢失</span>
          </div>
        </div>
        <span class="xd-note">单实例、开发、测试</span>
      </div>
      <div class="xd-group xd-fill">
        <span class="xd-group-label">Workflow.Database</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title">操作调用</span>
            <span class="xd-sub">写申请行 → StartAsync → 业务出错回滚</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-row">
            <span class="xd-tag is-brand">实例、书签写进调用方的工作单元</span>
            <span class="xd-tag">租约行当实例锁，跨进程互斥</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-brand is-left">
            <span class="xd-title"><span class="xd-good">申请行与流程实例一起回滚</span></span>
            <span class="xd-sub">任一节点都能推进任一实例</span>
          </div>
        </div>
        <span class="xd-note">生产、多实例、跨重启保留</span>
      </div>
    </div>
  </XdFigure>
</template>
