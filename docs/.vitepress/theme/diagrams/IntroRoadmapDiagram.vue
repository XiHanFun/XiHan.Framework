<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="计划中的能力按优先级排列，全部尚未实现；进入实现时先写规范的 RFC，再按阶段退出条件验收" :min-width="760">
    <div class="xd-row is-top">
      <div class="xd-group is-brand xd-fill">
        <span class="xd-group-label">高优先级</span>
        <div class="xd-col">
          <div class="xd-box is-muted"><span class="xd-title">Search.*</span><span class="xd-sub">索引与查询的抽象、内存实现与 Provider</span></div>
          <div class="xd-box is-muted"><span class="xd-title">Plugins.Wasm 转正</span><span class="xd-sub">公开面从 Experimental 走向稳定</span></div>
        </div>
      </div>
      <div class="xd-group xd-fill">
        <span class="xd-group-label">中优先级</span>
        <div class="xd-col">
          <div class="xd-box is-muted"><span class="xd-title">实时通信与网关的专门包</span></div>
          <div class="xd-box is-muted"><span class="xd-title">Actors.* · Kubernetes Operator</span></div>
          <div class="xd-box is-muted"><span class="xd-title">管道阶段内的并行分支</span></div>
        </div>
      </div>
      <div class="xd-group xd-fill">
        <span class="xd-group-label">低优先级</span>
        <div class="xd-col">
          <div class="xd-box is-muted"><span class="xd-title">更多 Provider</span><span class="xd-sub">MongoDB · NATS · Quartz 等</span></div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
