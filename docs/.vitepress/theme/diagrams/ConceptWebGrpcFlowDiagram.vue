<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="框架的 gRPC 不需要手写 .proto：服务端在运行时按 JSON Schema 在 protobuf 与 JSON 之间转换，同一份描述生成的 .proto 只交给客户端生成桩代码" :min-width="820">
    <div class="xd-col">
      <div class="xd-group">
        <span class="xd-group-label">客户端怎样拿到类型</span>
        <div class="xd-row">
          <div class="xd-box">
            <span class="xd-title">操作契约</span>
            <span class="xd-sub"><code>Expose.Grpc</code></span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box">
            <span class="xd-title">JSON Schema</span>
            <span class="xd-sub">编译期生成</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box is-brand">
            <span class="xd-title"><code>GET /operations.proto</code></span>
            <span class="xd-sub"><code>MapXiHanProto()</code></span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box">
            <span class="xd-title">客户端桩代码</span>
            <span class="xd-sub">各语言的 gRPC 生成器</span>
          </div>
        </div>
      </div>
      <div class="xd-group">
        <span class="xd-group-label">一次调用怎样执行</span>
        <div class="xd-row">
          <div class="xd-box">
            <span class="xd-title">客户端</span>
            <span class="xd-sub"><code>/Orders/Create</code></span>
          </div>
          <div class="xd-arrow-label">
            <span>HTTP/2 · protobuf</span>
            <span class="xd-arrow is-long" />
          </div>
          <div class="xd-box is-brand">
            <span class="xd-title"><code>MapXiHanGrpc()</code></span>
            <span class="xd-sub">按 Schema 解码成 JSON</span>
            <span class="xd-sub">元数据 → 调用上下文</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box">
            <span class="xd-title">内核管道与操作</span>
            <span class="xd-sub">认证 · 授权 · 校验 · 处理</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box">
            <span class="xd-title">响应</span>
            <span class="xd-sub">按 Schema 编码成 protobuf</span>
            <span class="xd-sub">状态码 · 尾部元数据</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
