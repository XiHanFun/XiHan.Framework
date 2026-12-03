<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const adapters = [
  { name: "HTTP", sub: "MapXiHanOperations · OpenAPI" },
  { name: "gRPC", sub: "一元方法 · /operations.proto" },
  { name: "MCP", sub: "tool" },
  { name: "命令行", sub: "invoke <操作 ID> · <resource> <verb>" },
  { name: "AI 工具", sub: "ai.tools@1 目录" },
];
</script>

<template>
  <XdFigure caption="一个操作只写一次：生成器在编译期产出登记代码与 Schema，特性把它登记进登记表，各协议适配器按 Expose 发布，调用都经调用器走同一条管道" :min-width="820">
    <div class="xd-col">
      <div class="xd-group">
        <span class="xd-group-label">编译期：你写的代码与生成的代码</span>
        <div class="xd-row">
          <div class="xd-col">
            <div class="xd-box is-left">
              <span class="xd-title"><code>[Operation(Id, …)]</code> 类</span>
              <span class="xd-sub">实现 <code>IOperation&lt;TRequest, TResponse&gt;</code></span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">请求 / 响应记录</span>
              <span class="xd-sub">登记进 <code>JsonSerializerContext</code></span>
            </div>
          </div>
          <div class="xd-arrow-label">
            <span>Kernel.Generators</span>
            <span class="xd-arrow is-long" />
          </div>
          <div class="xd-box is-brand xd-fill">
            <span class="xd-title"><code>GeneratedOperations</code></span>
            <span class="xd-sub"><code>Add&lt;类名&gt;()</code> · <code>AddGeneratedOperations()</code></span>
            <span class="xd-sub">契约 + 序列化元数据 + 请求 / 响应 JSON Schema</span>
          </div>
        </div>
      </div>
      <div class="xd-row">
        <span class="xd-arrow is-down" />
        <span class="xd-note">特性的 <code>Configure</code> 调用 <code>AddGeneratedOperations()</code></span>
      </div>
      <div class="xd-group">
        <span class="xd-group-label">运行期</span>
        <div class="xd-row">
          <div class="xd-box">
            <span class="xd-title"><code>OperationRegistry</code></span>
            <span class="xd-sub">按操作 ID 唯一</span>
          </div>
          <div class="xd-arrow-label">
            <span>按 Expose</span>
            <span class="xd-arrow" />
          </div>
          <div class="xd-col">
            <div v-for="adapter in adapters" :key="adapter.name" class="xd-box adapter">
              <span class="xd-title">{{ adapter.name }}</span>
              <span class="xd-sub">{{ adapter.sub }}</span>
            </div>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box">
            <span class="xd-title"><code>IOperationInvoker</code></span>
            <span class="xd-sub">把描述与载荷放进调用上下文</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box is-brand">
            <span class="xd-title">内核管道</span>
            <span class="xd-sub">授权 · 校验 · 事务</span>
            <span class="xd-sub">Handle：<code>HandleAsync</code></span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.adapter {
  min-width: 190px;
  padding: 4px 10px;
}
</style>
