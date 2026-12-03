<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const roots = ["App · ResolvedGraph · KernelOptions", "OperationRegistry · PermissionRegistry", "按类型登记的中间件", "TimeProvider · ILoggerFactory", "应用登记的单例"];
const scoped = ["操作实例（每次调用新建）", "IInvocationAccessor", "仓储 · 工作单元", "应用登记的作用域服务"];
const sources = ["HTTP 请求作用域", "命令行 · 每条命令", "消息派发 · 每条消息", "作业派发 · 每次运行", "测试基座 · 每次调用"];
</script>

<template>
  <XdFigure caption="根容器里是单例；每次调用一个服务作用域，InvocationContext.Services 指向它；调用之外的代码只拿到根容器，要作用域服务就自建作用域" :min-width="820">
    <div class="xd-row is-top">
      <div class="xd-group">
        <span class="xd-group-label">根容器 · 单例</span>
        <div class="xd-col">
          <div v-for="item in roots" :key="item" class="xd-box is-left">{{ item }}</div>
        </div>
      </div>

      <div class="xd-col is-center">
        <div class="xd-group is-brand">
          <span class="xd-group-label">调用作用域 · 一次调用一个</span>
          <div class="xd-col">
            <div v-for="item in scoped" :key="item" class="xd-box is-left is-brand">{{ item }}</div>
          </div>
        </div>
        <span class="xd-arrow is-up" />
        <div class="xd-group">
          <span class="xd-group-label">谁创建作用域</span>
          <div class="xd-grid" style="--xd-cols: 2">
            <span v-for="item in sources" :key="item" class="xd-tag">{{ item }}</span>
          </div>
        </div>
      </div>

      <div class="xd-group">
        <span class="xd-group-label">调用之外 · 只有根容器</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title">IHostedFeature.StartAsync</span>
            <span class="xd-sub">参数就是根容器</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">BackgroundLoop · BackgroundService</span>
            <span class="xd-sub">单例里的定时任务</span>
          </div>
          <div class="xd-box is-left is-muted">
            <span class="xd-title">IServiceScopeFactory</span>
            <span class="xd-sub">CreateAsyncScope 自建作用域</span>
          </div>
          <div class="xd-box is-left is-muted">
            <span class="xd-title">App.CreateContext + InvokeAsync</span>
            <span class="xd-sub">要走完整管道时</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
