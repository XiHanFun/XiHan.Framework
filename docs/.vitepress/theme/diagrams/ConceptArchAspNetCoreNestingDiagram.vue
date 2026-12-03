<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const stages = ["Observe", "Resilience", "Authenticate", "Tenant", "Authorize", "Validate", "Idempotency", "Transaction"];
</script>

<template>
  <XdFigure caption="UseXiHan() 本身是一个 ASP.NET Core 中间件：它之前的中间件在内核管道之外，它之后的中间件与端点整体成为 Handle 阶段；其他入口自己调用同一条内核管道" :min-width="900">
    <div class="xd-col">
      <div class="xd-group">
        <span class="xd-group-label">ASP.NET Core 请求管道（按 Program.cs 的书写顺序）</span>
        <div class="xd-row is-top">
          <div class="xd-box is-muted outside">
            <span class="xd-title">UseXiHan() 之前</span>
            <span class="xd-sub">路由、UseForwardedHeaders 等，只对 HTTP 生效</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-group is-brand xd-fill">
            <span class="xd-group-label">app.UseXiHan()：内核管道</span>
            <div class="xd-col">
              <div class="xd-row stages">
                <span class="xd-tag">Ingress</span>
                <template v-for="stage in stages" :key="stage">
                  <span class="xd-tag is-brand">{{ stage }}</span>
                </template>
              </div>
              <div class="xd-row">
                <span class="xd-arrow is-down" />
              </div>
              <div class="xd-box is-brand">
                <span class="xd-title">Handle</span>
                <span class="xd-sub">UseXiHan() 之后的 ASP.NET Core 中间件与端点：MapXiHanOperations() 映射的操作、最小 API</span>
              </div>
              <div class="xd-row">
                <span class="xd-tag">Egress：失败结果写成 Problem Details</span>
              </div>
            </div>
          </div>
        </div>
      </div>

      <div class="xd-row">
        <div class="xd-box is-left entry">
          <span class="xd-title">不经 UseXiHan() 包裹、自己进入内核管道的入口</span>
          <span class="xd-sub">gRPC 操作方法 · 命令行与 MCP stdio · 消息投递 · 作业触发 · 插件回调</span>
        </div>
        <span class="xd-arrow is-long is-brand" />
        <div class="xd-box is-brand">
          <span class="xd-title">同一条内核管道</span>
          <span class="xd-sub">经 App.InvokeAsync 或 IOperationInvoker 进入</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.outside {
  width: 170px;
}

.stages {
  flex-wrap: wrap;
}

.entry {
  width: 420px;
}
</style>
