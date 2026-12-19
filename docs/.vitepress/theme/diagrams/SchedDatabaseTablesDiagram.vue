<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const tables = [
  {
    name: "JobEntity",
    key: "Id = 作业名",
    cols: "JobTypeName · Data · Paused · Source · CodeFingerprint · 重试与时限五列",
    cas: "ActiveRunId + 并发戳：独占开始、完成、阻塞",
    brand: true,
  },
  {
    name: "TriggerEntity",
    key: "Id = 作业名/触发器名",
    cols: "Schedule 文本 · State · NextFireAt · Priority · AcquiredBy · Local · Transient",
    cas: "并发戳：抢占 Waiting → Acquired",
    brand: true,
  },
  {
    name: "JobRunEntity",
    key: "Id = 运行 ID",
    cols: "Job · State · ScheduledAt · CompletedAt · NodeId · ErrorCode · Sequence",
    cas: "并发戳：写回结果、取消请求、标记丢失",
    brand: false,
  },
  {
    name: "SchedulerNodeEntity",
    key: "Id = NodeId",
    cols: "StartedAt · LastHeartbeatAt",
    cas: "心跳；失联恢复时删除",
    brand: false,
  },
  {
    name: "SchedulerLeaseEntity",
    key: "Id = 资源名",
    cols: "Holder · Token · ExpiresAt",
    cas: "并发戳：插入、过期接管、按令牌续约",
    brand: false,
  },
];
</script>

<template>
  <XdFigure caption="数据库实现的五张表：作业行与触发器行上的并发戳承担集群互斥，运行、节点与租约各一张" :min-width="900">
    <div class="xd-grid" style="--xd-cols: 5">
      <div v-for="table in tables" :key="table.name" class="xd-box is-left" :class="{ 'is-brand': table.brand }">
        <span class="xd-title">{{ table.name }}</span>
        <span class="xd-sub"><code>{{ table.key }}</code></span>
        <span class="xd-sub">{{ table.cols }}</span>
        <span class="xd-tag">{{ table.cas }}</span>
      </div>
    </div>
  </XdFigure>
</template>
