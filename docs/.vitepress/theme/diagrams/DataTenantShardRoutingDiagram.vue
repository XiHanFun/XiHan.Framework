<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="分片从租户属性推出，经调用上下文或 TenantShardScope 交给持久化 Provider；SqlSugar 按实体落点分库，EF Core 整个 DbContext 切到分片库" :min-width="820">
    <div class="xd-row is-top">
      <div class="xd-col">
        <div class="xd-box is-left">
          <span class="xd-title">租户 acme 的属性</span>
          <span class="xd-sub"><code>ConnectionString</code> = Host=…;Database=acme</span>
          <span class="xd-sub"><code>DatabaseProvider</code> = postgresql</span>
          <span class="xd-sub"><code>Shard.&lt;key&gt;</code> → 透传属性 &lt;key&gt;</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box">
          <span class="xd-title"><code>TenantStoreShardResolver</code></span>
          <span class="xd-sub">每次读 ITenantStore，自己不缓存</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box is-brand">
          <span class="xd-title"><code>TenantShard</code></span>
          <span class="xd-sub">TenantId · ConnectionString · Provider · Properties</span>
        </div>
      </div>
      <div class="xd-col is-center mid">
        <span class="xd-arrow" />
      </div>
      <div class="xd-col">
        <div class="xd-box is-left">
          <span class="xd-title">经管道：Tenant 阶段</span>
          <span class="xd-sub">写进调用上下文，<code>context.FindTenantShard()</code></span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">管道外：<code>TenantShardScope</code></span>
          <span class="xd-sub"><code>BindTenantAsync</code> / <code>Bind</code>，优先于调用上下文</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box">
          <span class="xd-title"><code>TenantShardBinding.Resolve</code></span>
          <span class="xd-sub">建客户端时取一次，之后作用域不能再改绑</span>
        </div>
      </div>
      <div class="xd-col is-center mid">
        <span class="xd-arrow" />
      </div>
      <div class="xd-col">
        <div class="xd-group">
          <span class="xd-group-label">Persistence.SqlSugar</span>
          <div class="xd-col">
            <div class="xd-box"><code>default</code><span class="xd-sub">平台表：租户目录、授予、发件箱</span></div>
            <div class="xd-box is-brand"><code>shard</code><span class="xd-sub">实现 IMultiTenant 的实体</span></div>
          </div>
        </div>
        <div class="xd-group">
          <span class="xd-group-label">Persistence.EntityFrameworkCore</span>
          <div class="xd-box is-brand">整个 DbContext 连分片库<span class="xd-sub">平台表要另起 DbContext</span></div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.mid {
  justify-content: center;
  align-self: center;
}
</style>
