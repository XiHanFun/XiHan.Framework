<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const groups = [
  { name: "Entities", items: ["IEntity<TKey>", "IAggregateRoot<TKey>", "IHasCreationTime", "IHasModificationTime", "IHasConcurrencyStamp", "ISoftDeletable", "IMultiTenant"] },
  { name: "Events", items: ["IDomainEvent", "IHasDomainEvents", "DomainEventBuffer"] },
  { name: "ValueObjects", items: ["IValueObject"] },
  { name: "Specifications", items: ["ISpecification<T>", "Specification<T>", "Specification"] },
];
</script>

<template>
  <XdFigure caption="Domain 只有协议接口、有界的事件缓冲与规约组合器，只依赖 Primitives；持久化与消息按这些接口工作" :min-width="760">
    <div class="xd-col is-center">
      <div class="xd-row is-top">
        <div class="xd-box is-muted user">
          <span class="xd-title">Persistence.Abstractions</span>
          <span class="xd-sub">仓储按协议维护字段、施加过滤</span>
        </div>
        <div class="xd-box is-muted user">
          <span class="xd-title">Persistence.Generators</span>
          <span class="xd-sub">按协议接口生成登记与规约</span>
        </div>
        <div class="xd-box is-muted user">
          <span class="xd-title">应用的领域层</span>
          <span class="xd-sub">实体、值对象、事件、规约</span>
        </div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-group is-brand">
        <span class="xd-group-label">XiHan.Framework.Domain</span>
        <div class="xd-row is-top">
          <div v-for="group in groups" :key="group.name" class="xd-col">
            <span class="xd-title">{{ group.name }}</span>
            <span v-for="item in group.items" :key="item" class="xd-tag">{{ item }}</span>
          </div>
        </div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-box">
        <span class="xd-title">Primitives</span>
        <span class="xd-sub">唯一的依赖</span>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.user {
  width: 200px;
}
</style>
