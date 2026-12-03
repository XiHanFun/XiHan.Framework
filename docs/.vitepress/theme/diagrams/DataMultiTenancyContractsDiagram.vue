<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="抽象包放契约、中间件与两个缺省解析器；Provider 只实现存储与管理，持久化 Provider 经 TenantShardBinding 读分片，一致性套件守住替换" :min-width="800">
    <div class="xd-col">
      <div class="xd-layer">
        <span class="xd-layer-name">使用方</span>
        <span class="xd-layer-body">
          <code>TenantResolutionMiddleware</code>（Tenant 阶段）·
          持久化 Provider 经 <code>TenantShardBinding.Resolve</code> 选连接 ·
          管道外代码经 <code>TenantShardScope</code> 绑定分片 ·
          处理器读 <code>context.GetSecurity().Tenant</code>
        </span>
      </div>
      <div class="xd-layer is-brand">
        <span class="xd-layer-name">MultiTenancy.Abstractions</span>
        <span class="xd-layer-body">
          <code>ITenantResolver</code> · <code>ITenantStore</code> · <code>ITenantAdministration</code> · <code>ITenantShardResolver</code> ·
          <code>ClaimTenantResolver</code> · <code>BaggageTenantResolver</code> · <code>TenantStoreShardResolver</code> · <code>MultiTenancyOptions</code>
        </span>
      </div>
      <div class="xd-row is-top">
        <div class="xd-box is-left xd-fill">
          <span class="xd-title">MultiTenancy.InMemory（role: default）</span>
          <span class="xd-sub"><code>InMemoryTenantStore</code>：配置装载，有容量上限</span>
        </div>
        <div class="xd-box is-left xd-fill">
          <span class="xd-title">MultiTenancy.Database（role: provider）</span>
          <span class="xd-sub"><code>DatabaseTenantStore</code> + <code>TenantRecordStore</code>：表 TenantRecord</span>
        </div>
        <div class="xd-box is-left is-muted xd-fill">
          <span class="xd-title">应用自己的实现</span>
          <span class="xd-sub">自定义存储、解析器或分片解析器</span>
        </div>
      </div>
      <div class="xd-layer">
        <span class="xd-layer-name">MultiTenancy.Conformance</span>
        <span class="xd-layer-body">
          <code>TenantStoreConformance</code> · <code>TenantShardResolverConformance</code> · <code>TenantAdministrationConformance</code>
        </span>
      </div>
    </div>
  </XdFigure>
</template>
