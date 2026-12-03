<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="一个作用域只有一个应用的 DbContext：仓储、工作单元与应用注入的上下文是同一个实例，连接在工作单元开始时定下，第一次写入才开事务" :min-width="760">
    <div class="xd-row is-top">
      <div class="xd-group">
        <span class="xd-group-label">一个服务作用域（一次调用）</span>
        <div class="xd-col">
          <div class="xd-box"><code>IRepository&lt;Order, Guid&gt;</code></div>
          <div class="xd-box"><code>EntityFrameworkCoreUnitOfWork.Context</code></div>
          <div class="xd-box">应用注入的 <code>AppDbContext</code></div>
        </div>
      </div>
      <div class="xd-col is-center center">
        <span class="xd-note">同一个实例</span>
        <span class="xd-arrow is-long" />
      </div>
      <div class="xd-col">
        <div class="xd-box is-brand">
          <span class="xd-title">AppDbContext</span>
          <span class="xd-sub">AddDbContext 注册，作用域生命周期</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box is-left">
          <span class="xd-title">工作单元开始时选连接（只选一次）</span>
          <span class="xd-sub">绑定了命名连接 → <code>Connections:&lt;name&gt;</code> 的连接串</span>
          <span class="xd-sub">否则带租户分片 → 分片连接串（属性含 tenant、provider）</span>
          <span class="xd-sub">否则 → 绑定 <code>db</code>（<code>XiHan:Bindings:db</code>）</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box is-left">
          <span class="xd-title">第一次写入：<code>EnsureTransactionAsync</code> 开事务</span>
          <span class="xd-sub">只读的调用不开事务；每次写入立即 SaveChanges，本事务内可见</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box is-left">
          <span class="xd-title">处理器成功 → 提交；失败 → 回滚并清空变更跟踪</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.center {
  justify-content: center;
}
</style>
