<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const groups = [
  { name: "Repositories", items: ["IRepository<TEntity, TKey>", "AddRepository", "IRepositoryRegistrar"], brand: true },
  { name: "Queries", items: ["EntityQuery<T>", "Ordering<T>", "TimeRange"], brand: true },
  { name: "UnitOfWork", items: ["IUnitOfWork", "UnitOfWorkOptions", "UnitOfWorkMiddleware", "UnitOfWorkScope", "IDomainEventDispatcher"], brand: true },
  { name: "Filters", items: ["IEntityFilter<T>", "EntityFilters", "IEntityFilterBypassObserver"], brand: false },
  { name: "Identifiers", items: ["IIdGenerator<TKey>", "GuidV7IdGenerator", "SnowflakeIdFeature"], brand: false },
  { name: "根命名空间", items: ["PersistenceConventions", "PersistenceErrors", "PersistenceCapabilities", "[EntityIndex]", "[LongText]"], brand: false },
  { name: "DataSources", items: ["IDataSourceProvider", "DataSourceDefinition", "AddDataSourceRegistry"], brand: false },
  { name: "Schema", items: ["ISchemaReader", "IEntityCatalog", "AddUnsupportedSchemaReader"], brand: false },
];
</script>

<template>
  <XdFigure caption="Persistence.Abstractions 按命名空间分组：上排是操作代码直接用到的契约，下排是 Provider 实现时依赖的约定与扩展点" :min-width="800">
    <div class="xd-col">
      <div class="xd-grid" style="--xd-cols: 4">
        <div v-for="group in groups" :key="group.name" class="xd-box is-left" :class="{ 'is-brand': group.brand }">
          <span class="xd-title">{{ group.name }}</span>
          <span v-for="item in group.items" :key="item" class="xd-sub"><code>{{ item }}</code></span>
        </div>
      </div>
      <div class="xd-row">
        <div class="xd-box is-muted xd-fill">
          <span class="xd-title">操作与后台任务</span>
          <span class="xd-sub">注入仓储、标识生成器，构造查询</span>
        </div>
        <div class="xd-box is-muted xd-fill">
          <span class="xd-title">Provider（InMemory、EF Core、SqlSugar、你自己的）</span>
          <span class="xd-sub">实现仓储与工作单元，用协议约定写字段，通过一致性套件</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
