<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const rows = [
  { contract: "IEntity<TKey>", field: "Id", provider: "按标识查找、判重；标识由应用生成" },
  { contract: "IAggregateRoot<TKey>", field: "DomainEvents", provider: "写入成功后登记到工作单元，提交前派发事件" },
  { contract: "IHasCreationTime", field: "CreatedAt", provider: "新增时写入当前 UTC 时间" },
  { contract: "IHasModificationTime", field: "ModifiedAt", provider: "更新时写入当前 UTC 时间" },
  { contract: "IHasConcurrencyStamp", field: "ConcurrencyStamp", provider: "写入时刷新；更新游离实例时比对，不符即冲突" },
  { contract: "ISoftDeletable", field: "IsDeleted · DeletedAt", provider: "删除改为打标；查询默认排除" },
  { contract: "IMultiTenant", field: "TenantId", provider: "新增时写当前租户；只对同一租户可见" },
];
</script>

<template>
  <XdFigure caption="实体只声明实现哪些协议接口，对应字段由 Provider 按接口维护，实体不继承任何基类" :min-width="720">
    <div class="xd-col">
      <div v-for="row in rows" :key="row.contract" class="xd-row line">
        <div class="xd-box is-left contract">
          <code>{{ row.contract }}</code>
          <span class="xd-sub">{{ row.field }}</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box is-left xd-fill" :class="{ 'is-brand': row.contract.startsWith('IAggregateRoot') }">
          <span class="xd-sub">{{ row.provider }}</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.line {
  gap: 8px;
}

.contract {
  width: 220px;
}
</style>
