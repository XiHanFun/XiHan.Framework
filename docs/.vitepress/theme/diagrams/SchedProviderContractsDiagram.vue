<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="规则全部在抽象包的引擎里，Provider 只实现存储与选举两个窄契约，所以各实现的语义只有一份" :min-width="760">
    <div class="xd-col">
      <div class="xd-layer">
        <span class="xd-layer-name">应用</span>
        <span class="xd-layer-body"><code>IJob</code> · <code>AddJob</code> / <code>AddJobType</code> / <code>AddJobCalendar</code> · <code>IJobScheduler</code> · <code>ILeaderElection</code>（自己的单例工作）</span>
      </div>
      <div class="xd-layer is-brand">
        <span class="xd-layer-name">引擎（本包）</span>
        <span class="xd-layer-body"><code>JobSchedulerEngine</code>：轮询、计划推算、misfire、阻塞、暂停、重试、时限、失联恢复、历史清理、事件 · <code>JobDispatcher</code> 经管道执行</span>
      </div>
      <div class="xd-row">
        <div class="xd-layer xd-fill">
          <span class="xd-layer-name">契约</span>
          <span class="xd-layer-body"><code>IJobStore</code>：读写、原子抢占、独占开始、阻塞、心跳、失联恢复</span>
        </div>
        <div class="xd-layer xd-fill">
          <span class="xd-layer-name">契约</span>
          <span class="xd-layer-body"><code>ILeaderElection</code>：租约的获取、续约、释放</span>
        </div>
      </div>
      <div class="xd-row is-top">
        <div class="xd-group xd-fill">
          <span class="xd-group-label">Scheduling.InMemory</span>
          <div class="xd-col">
            <span class="xd-tag">InMemoryJobStore</span>
            <span class="xd-tag">InMemoryLeaderElection</span>
          </div>
        </div>
        <div class="xd-group xd-fill">
          <span class="xd-group-label">Scheduling.Database</span>
          <div class="xd-col">
            <span class="xd-tag">DatabaseJobStore</span>
            <span class="xd-tag">DatabaseLeaderElection</span>
          </div>
        </div>
        <div class="xd-group xd-fill">
          <span class="xd-group-label">Scheduling.Kubernetes</span>
          <div class="xd-col">
            <span class="xd-tag">KubernetesLeaderElection</span>
          </div>
        </div>
        <div class="xd-group xd-fill">
          <span class="xd-group-label">Scheduling.Conformance</span>
          <div class="xd-col">
            <span class="xd-tag is-brand">JobStoreConformance</span>
            <span class="xd-tag is-brand">LeaderElectionConformance</span>
            <span class="xd-tag is-brand">JobSchedulerConformance</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
