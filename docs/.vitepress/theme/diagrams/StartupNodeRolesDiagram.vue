<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="同一个程序集、同一张能力图谱部署成两类节点：XiHan:Hosting:Roles 只决定本节点映射哪些端点、启动哪些特性与后台循环，消息与作业经共享的 Provider 交给 worker 节点" :min-width="760">
    <div class="xd-col is-center">
      <div class="xd-box is-muted">
        <span class="xd-title">同一份装配</span>
        <span class="xd-sub">AddXiHan 回调相同 · 能力图谱、操作登记表与权限表在每个节点上一致</span>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-row is-top">
        <div class="xd-group is-brand">
          <span class="xd-group-label">Roles = ["http"]</span>
          <div class="xd-col">
            <div class="xd-box is-left">
              <span class="xd-title">映射协议端点</span>
              <span class="xd-sub">MapXiHanOperations · Grpc · Mcp · CloudEvents …</span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">发布消息、登记作业</span>
              <span class="xd-sub">发件箱照常投递</span>
            </div>
            <div class="xd-box is-left is-muted">
              <span class="xd-title">不消费、不调度</span>
              <span class="xd-sub">清单只声明 worker 角色的特性在这里休眠</span>
            </div>
          </div>
        </div>

        <div class="xd-row shared">
          <span class="xd-arrow" />
          <div class="xd-box is-brand">
            <span class="xd-title">共享的 Provider</span>
            <span class="xd-sub">消息代理 · 数据库调度</span>
            <span class="xd-sub">数据库工作流</span>
          </div>
          <span class="xd-arrow" />
        </div>

        <div class="xd-group">
          <span class="xd-group-label">Roles = ["worker"]</span>
          <div class="xd-col">
            <div class="xd-box is-left is-muted">
              <span class="xd-title">不映射协议端点</span>
              <span class="xd-sub">探针 MapXiHanHealth 照常</span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">消费消息</span>
              <span class="xd-sub">交出全部订阅</span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">调度与工作流轮询</span>
              <span class="xd-sub">参与选主、推进到期书签</span>
            </div>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.shared {
  align-self: center;
}
</style>
