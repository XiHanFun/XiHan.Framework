<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const conditions = [
  { name: "业务规约", source: "EntityQuery.Where(spec)", brand: true },
  { name: "未软删除", source: "实现 ISoftDeletable 时；IncludeDeleted = true 放开", brand: false },
  { name: "当前租户", source: "实现 IMultiTenant 时；取工作单元的 TenantId", brand: false },
  { name: "实体过滤器", source: "AddEntityFilter 登记的，按名可暂停", brand: false },
];
</script>

<template>
  <XdFigure caption="一次读取的条件是四类条件的与：只有业务规约由调用方写，其余三类由仓储按实体协议与登记自动施加" :min-width="760">
    <div class="xd-row">
      <div class="xd-col">
        <div v-for="condition in conditions" :key="condition.name" class="xd-box is-left cond" :class="{ 'is-brand': condition.brand }">
          <span class="xd-title">{{ condition.name }}</span>
          <span class="xd-sub">{{ condition.source }}</span>
        </div>
      </div>
      <div class="xd-arrow-label">
        <span>AND</span>
        <span class="xd-arrow" />
      </div>
      <div class="xd-col is-center">
        <div class="xd-box">
          <span class="xd-title">Provider 查询</span>
          <span class="xd-sub">内存判定，或翻译成 SQL</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box">
          <span class="xd-title">OrderBy 排序</span>
          <span class="xd-sub">按声明顺序叠加</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box">
          <span class="xd-title">Page(skip, take)</span>
          <span class="xd-sub">take 不超过 1000，超出即拒绝</span>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-col">
        <div class="xd-box is-muted">
          <span class="xd-title">ListAsync</span>
          <span class="xd-sub">一页实体</span>
        </div>
        <div class="xd-box is-muted">
          <span class="xd-title">CountAsync</span>
          <span class="xd-sub">总数，忽略排序与分页</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.cond {
  width: 260px;
}
</style>
