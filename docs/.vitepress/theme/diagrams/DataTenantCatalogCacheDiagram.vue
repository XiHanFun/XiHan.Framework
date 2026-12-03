<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="多实例共享一张 TenantRecord 表与一个缓存：写入方在写入时与提交之后各失效一次，别的实例经两级缓存的变更通知随即丢掉本机副本" :min-width="820">
    <div class="xd-row is-top">
      <div class="xd-group inst">
        <span class="xd-group-label">实例 A：管理操作</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title">处理器 → <code>ITenantAdministration</code></span>
            <span class="xd-sub">即作用域服务 <code>TenantRecordStore</code></span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-left">
            <span class="xd-title"><code>UpsertAsync</code> / <code>RemoveAsync</code></span>
            <span class="xd-sub">调用方的工作单元里批量写入，逐项结果</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-left is-brand">
            <span class="xd-title">失效两次</span>
            <span class="xd-sub">写入时一次；作用域释放（提交之后）再一次</span>
          </div>
        </div>
      </div>
      <div class="xd-col shared">
        <div class="xd-box">
          <span class="xd-title">数据库表 <code>TenantRecord</code></span>
          <span class="xd-sub">平台级数据，删除留墓碑</span>
        </div>
        <div class="xd-box is-brand">
          <span class="xd-title"><code>ICache</code> 区 <code>multitenancy:tenants</code></span>
          <span class="xd-sub">按租户换代数失效，作用于所有共用缓存的实例</span>
          <span class="xd-sub">多实例：Caching.Redis + Caching.Hybrid</span>
        </div>
      </div>
      <div class="xd-group inst">
        <span class="xd-group-label">实例 B：Tenant 阶段</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title"><code>DatabaseTenantStore.FindAsync</code></span>
            <span class="xd-sub">单例，先查缓存（不存在也缓存）</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-left">
            <span class="xd-title">未命中：新作用域读库</span>
            <span class="xd-sub">只读工作单元、读主库、不经管道</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-left">
            <span class="xd-title">写回缓存</span>
            <span class="xd-sub">存活 CacheTimeToLiveSeconds（30），只是兜底</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.inst {
  width: 280px;
}

.shared {
  flex: 1 1 0;
  justify-content: center;
}
</style>
