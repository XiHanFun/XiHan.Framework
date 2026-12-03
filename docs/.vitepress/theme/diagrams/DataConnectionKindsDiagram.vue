<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="约定连接随调用进出工作单元，运行时数据源由单例注册表另行管理、不进任何事务；读库结构与实体目录两头都能用" :min-width="780">
    <div class="xd-row is-top">
      <div class="xd-group is-brand scoped">
        <span class="xd-group-label">约定连接：作用域客户端 / DbContext，参与工作单元</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title"><code>default</code> 默认连接</span>
            <span class="xd-sub">绑定 <code>db</code> → <code>XiHan:Bindings:db</code>；业务数据与平台表</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">命名连接</span>
            <span class="xd-sub"><code>XiHan:Persistence:&lt;Provider&gt;:Connections:&lt;name&gt;</code>；实体以 <code>AddRepository(connection)</code> 登记</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title"><code>shard</code> 分片连接</span>
            <span class="xd-sub">租户属性 <code>ConnectionString</code> 推出；只在带分片的调用里存在</span>
          </div>
        </div>
      </div>
      <div class="xd-group runtime">
        <span class="xd-group-label">运行时数据源：单例 DataSourceRegistry，不参与工作单元</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title"><code>DataSourceDefinition</code></span>
            <span class="xd-sub">名字、数据库类型、连接串，来自应用自己的记录</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-left">
            <span class="xd-title"><code>GetOrAddAsync</code> / <code>TestAsync</code> / <code>RemoveAsync</code></span>
            <span class="xd-sub">每个数据源一个 <code>SqlSugarScope</code>，上限 <code>MaxCount</code>（64）</span>
          </div>
        </div>
      </div>
    </div>
    <div class="xd-gap" />
    <div class="xd-row">
      <div class="xd-box">
        <span class="xd-title"><code>ISchemaReader</code></span>
        <span class="xd-sub">dataSource 为 null 读默认连接，否则读运行时数据源</span>
      </div>
      <div class="xd-box">
        <span class="xd-title"><code>IEntityCatalog</code></span>
        <span class="xd-sub">列出已登记实体的表、列、协议与索引</span>
      </div>
      <div class="xd-box is-muted">
        <span class="xd-title">EF Core / 内存实现</span>
        <span class="xd-sub">有实体目录；运行时数据源与读结构返回 PERSISTENCE_UNAVAILABLE_008</span>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.scoped,
.runtime {
  flex: 1 1 0;
}
</style>
