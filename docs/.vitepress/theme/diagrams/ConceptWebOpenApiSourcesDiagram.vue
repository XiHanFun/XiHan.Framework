<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="框架走代码优先：C# 契约在编译期生成 JSON Schema，OpenAPI 文档、gRPC 的 .proto、MCP 的 tool 描述与运行期校验都读这同一份 Schema" :min-width="780">
    <div class="xd-row">
      <div class="xd-col">
        <div class="xd-box is-left">
          <span class="xd-title">操作契约</span>
          <span class="xd-sub"><code>[Operation]</code> 与请求、响应类型</span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">XML 文档注释</span>
          <span class="xd-sub">类型与属性的 <code>&lt;summary&gt;</code></span>
        </div>
      </div>
      <div class="xd-arrow-label">
        <span>编译期</span>
        <span class="xd-arrow is-long" />
      </div>
      <div class="xd-box is-brand">
        <span class="xd-title">Kernel.Generators</span>
        <span class="xd-sub">JSON Schema（draft 2020-12）</span>
        <span class="xd-sub">操作登记表</span>
      </div>
      <div class="xd-arrow-label">
        <span>运行期读取</span>
        <span class="xd-arrow is-long is-brand" />
      </div>
      <div class="xd-col">
        <div class="xd-box is-left">
          <span class="xd-title">OpenAPI 3.1 文档</span>
          <span class="xd-sub"><code>MapXiHanOpenApi()</code> · <code>/openapi.json</code></span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">gRPC 的 .proto</span>
          <span class="xd-sub"><code>MapXiHanProto()</code> · <code>/operations.proto</code></span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">MCP tool 描述</span>
          <span class="xd-sub"><code>tools/list</code> 的 <code>inputSchema</code></span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">请求校验</span>
          <span class="xd-sub">管道 Validate 阶段</span>
        </div>
      </div>
    </div>
    <div class="xd-note">OpenAPI 文档另外合并：同一条路由推导规则、权限码注册表、消息目录里的标题与说明、宿主端点表里的普通端点与认证方案</div>
  </XdFigure>
</template>
