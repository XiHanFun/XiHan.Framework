<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="生成器在编译期找出本项目实现 IEntity&lt;TKey&gt; 的实体，写出一个 GeneratedEntities.g.cs；EF Core 的登记与过滤规约按条件出现" :min-width="800">
    <div class="xd-row is-top">
      <div class="xd-group">
        <span class="xd-group-label">本项目的源码</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <code>Order : IAggregateRoot&lt;Guid&gt;</code>
            <span class="xd-sub">ISoftDeletable · IMultiTenant</span>
          </div>
          <div class="xd-box is-left">
            <code>Invoice : IEntity&lt;long&gt;</code>
            <span class="xd-sub">IHasCreationTime</span>
          </div>
          <div class="xd-box is-left is-muted">
            <span class="xd-sub">抽象类、静态类、没有基类列表的类型不是候选</span>
          </div>
        </div>
      </div>
      <div class="xd-arrow-label">
        <span>EntityGenerator</span>
        <span class="xd-arrow is-brand is-long" />
        <span>XHP001–XHP004</span>
      </div>
      <div class="xd-group is-brand xd-fill">
        <span class="xd-group-label">GeneratedEntities.g.cs</span>
        <div class="xd-col">
          <div class="xd-box is-left is-brand">
            <code>GeneratedEntities.AddGeneratedRepositories(this IServiceCollection)</code>
            <span class="xd-sub">总是生成：每个实体一行 AddRepository&lt;TEntity, TKey&gt;()</span>
          </div>
          <div class="xd-box is-left">
            <code>GeneratedEntities.ApplyGeneratedEntities(this ModelBuilder …)</code>
            <span class="xd-sub">编译能看到 EF Core 的 ModelBuilder 时生成；引用了 EF Core Provider 时多一个 DatabaseFacade 参数并应用持久化约定</span>
          </div>
          <div class="xd-box is-left">
            <code>OrderFilters</code>
            <span class="xd-sub">只为软删除或多租户实体生成：NotDeleted、ForTenant(tenantId)、两者都有时 ActiveFor(tenantId)</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
