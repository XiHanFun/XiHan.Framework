<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="SQLite 上的时间列核对：默认连接与命名连接在启动时核对，租户分片库在首次绑定时核对；不符就不放行，核对只读、不改库" :min-width="780">
    <div class="xd-row is-top">
      <div class="xd-group col">
        <span class="xd-group-label">启动（StartAsync）</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title">取一次模型</span>
            <span class="xd-sub">索引声明、部分唯一索引支持在这里失败</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-left">
            <span class="xd-title">逐个连接：默认连接，再到登记了实体的命名连接</span>
            <span class="xd-sub">开着 EnsureCreated 时先建表</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-left is-brand">
            <span class="xd-title">核对 UTC ticks 列</span>
            <span class="xd-sub">声明类型不是 INTEGER，或抽样到非整数</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-muted">不符：启动失败 PERSISTENCE_VALIDATION_008</div>
        </div>
      </div>
      <div class="xd-group col">
        <span class="xd-group-label">调用（工作单元开始时）</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title">DbContext 建在租户分片上</span>
            <span class="xd-sub">Tenant 阶段解析出的分片，或 TenantShardScope 绑定的</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-left">
            <span class="xd-title">这个分片库核对过吗</span>
            <span class="xd-sub">按连接串记在进程内，至多 VerifiedShardCapacity（1024）条</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-left is-brand">
            <span class="xd-title">没核对过：同样的范围与判定核对一次</span>
            <span class="xd-sub">同一分片并发首绑只查一次</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-muted">不符：这次工作单元开不起来，其他租户照常</div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.col {
  flex: 1 1 0;
}
</style>
