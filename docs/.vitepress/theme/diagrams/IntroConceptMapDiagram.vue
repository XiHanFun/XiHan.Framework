<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="启动期由特性与清单装配出能力图谱和管道；运行期每次调用穿过同一条管道，在 Handle 阶段执行操作，操作只经子系统抽象访问实现" :min-width="760">
    <div class="xd-row is-top">
      <div class="xd-group xd-fill">
        <span class="xd-group-label">启动期：装配</span>
        <div class="xd-col">
          <div class="xd-box"><span class="xd-title">特性 <code>IFeature</code></span><span class="xd-sub">清单 Manifest：提供与依赖的能力 ID</span></div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-brand"><span class="xd-title">能力图谱</span><span class="xd-sub">按能力 ID 求解、拓扑排序，选出 Provider</span></div>
          <span class="xd-arrow is-down" />
          <div class="xd-box"><span class="xd-title">Configure</span><span class="xd-sub">登记服务、中间件、权限码、操作</span></div>
        </div>
      </div>
      <div class="xd-col mid">
        <span class="xd-note">装配结果</span>
        <span class="xd-arrow is-long" />
      </div>
      <div class="xd-group xd-fill">
        <span class="xd-group-label">运行期：调用</span>
        <div class="xd-col">
          <div class="xd-box is-muted"><span class="xd-title">协议适配器</span><span class="xd-sub">HTTP · gRPC · MCP · 命令行 · 消息 · 作业 · 插件</span></div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-brand"><span class="xd-title">执行管道</span><span class="xd-sub">十一个固定阶段，携带 InvocationContext</span></div>
          <span class="xd-arrow is-down" />
          <div class="xd-box"><span class="xd-title">操作 <code>IOperation</code></span><span class="xd-sub">Handle 阶段执行，返回 Result 或 Error</span></div>
          <span class="xd-arrow is-down" />
          <div class="xd-row">
            <div class="xd-box"><span class="xd-title">默认实现</span><span class="xd-sub">InMemory · FileSystem</span></div>
            <span class="xd-note">或</span>
            <div class="xd-box"><span class="xd-title">Provider</span><span class="xd-sub">EF Core · Redis · Kafka …</span></div>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.mid {
  align-items: center;
  justify-content: center;
}
</style>
