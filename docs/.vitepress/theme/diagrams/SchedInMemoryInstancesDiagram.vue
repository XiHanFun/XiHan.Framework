<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="内存实现的存储与租约都在各自进程里：两个实例各当自己是领导者，换成 Kubernetes 选举后集群唯一的作业只在持有 Lease 的 Pod 上运行" :min-width="820">
    <div class="xd-row is-top">
      <div class="xd-group xd-fill">
        <span class="xd-group-label">只用 Scheduling.InMemory</span>
        <div class="xd-row is-top">
          <div class="xd-group">
            <span class="xd-group-label">实例 A</span>
            <div class="xd-col">
              <span class="xd-tag">InMemoryJobStore</span>
              <span class="xd-tag">InMemoryLeaderElection：领导者</span>
              <div class="xd-box is-brand"><span class="xd-title">reports.nightly 运行</span></div>
            </div>
          </div>
          <div class="xd-group">
            <span class="xd-group-label">实例 B</span>
            <div class="xd-col">
              <span class="xd-tag">InMemoryJobStore</span>
              <span class="xd-tag">InMemoryLeaderElection：领导者</span>
              <div class="xd-box is-brand"><span class="xd-title">reports.nightly 也运行</span></div>
            </div>
          </div>
        </div>
        <span class="xd-note">集群唯一的作业各跑一份</span>
      </div>
      <div class="xd-group xd-fill">
        <span class="xd-group-label">InMemory + Scheduling.Kubernetes</span>
        <div class="xd-row is-top">
          <div class="xd-group">
            <span class="xd-group-label">Pod A</span>
            <div class="xd-col">
              <span class="xd-tag">InMemoryJobStore</span>
              <span class="xd-tag is-brand">持有 Lease</span>
              <div class="xd-box is-brand"><span class="xd-title">reports.nightly 运行</span></div>
            </div>
          </div>
          <div class="xd-group">
            <span class="xd-group-label">Pod B</span>
            <div class="xd-col">
              <span class="xd-tag">InMemoryJobStore</span>
              <span class="xd-tag">没有 Lease</span>
              <div class="xd-box is-muted"><span class="xd-title">按计划的触发放回等待</span></div>
            </div>
          </div>
        </div>
        <span class="xd-note">RunOnEveryInstance 的作业、入队与重试仍在各自进程里运行</span>
      </div>
    </div>
  </XdFigure>
</template>
