<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="OpenAPI 文档由运行中的登记表、编译期 Schema、权限注册表与端点表在请求时生成，按分组与区域缓存，不是另写的一套描述" :min-width="900">
    <div class="xd-row is-top">
      <div class="xd-group">
        <span class="xd-group-label">输入（与路由、绑定同源）</span>
        <div class="xd-col">
          <span class="xd-tag">操作登记表 · 路由推导（含覆盖与前缀）</span>
          <span class="xd-tag">Kernel.Generators 生成的请求 / 响应 Schema</span>
          <span class="xd-tag">PermissionRegistry · 契约的权限与策略</span>
          <span class="xd-tag">宿主端点表：普通端点、认证方案</span>
          <span class="xd-tag">消息目录 · XML 文档注释</span>
          <span class="xd-tag">OpenApiOptions · IOpenApiGroupSource</span>
        </div>
      </div>
      <span class="xd-arrow is-long" />
      <div class="xd-col">
        <div class="xd-box is-brand">
          <span class="xd-title"><code>OpenApiDocumentBuilder</code></span>
          <span class="xd-sub">OpenAPI 3.1 · UTF-8 字节</span>
          <span class="xd-sub">按（分组, 区域）缓存</span>
          <span class="xd-sub">登记表或分组来源变化时作废</span>
        </div>
      </div>
      <span class="xd-arrow is-long" />
      <div class="xd-col">
        <div class="xd-box is-left">
          <span class="xd-title"><code>MapXiHanOpenApi()</code></span>
          <span class="xd-sub">/openapi.json · /openapi/&lt;组名&gt;.json</span>
          <span class="xd-sub">绕过管道，带 Content-Language</span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title"><code>OpenApiDocumentSource.FromServices</code></span>
          <span class="xd-sub">不发请求导出同一份字节</span>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-col">
        <span class="xd-tag">Scalar、Swagger UI</span>
        <span class="xd-tag">客户端代码生成器</span>
        <span class="xd-tag">CI 里与仓库里的文件比对</span>
      </div>
    </div>
  </XdFigure>
</template>
