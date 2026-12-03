<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="微内核居中，能力沿三条轴扩展：能力包在进程内按能力 ID 组合，插件以三种隔离级别接入，协议适配器把同一份操作契约暴露到不同的线上协议" :min-width="820">
    <div class="xd-row">
      <div class="xd-group xd-fill">
        <span class="xd-group-label">能力包</span>
        <div class="xd-col">
          <div class="xd-box"><span class="xd-title">抽象 + 默认实现</span><span class="xd-sub">InMemory · FileSystem</span></div>
          <div class="xd-box"><span class="xd-title">Provider</span><span class="xd-sub">EF Core · SqlSugar · Redis · RabbitMQ · Kafka · S3 …</span></div>
          <div class="xd-box is-muted"><span class="xd-title">应用自己的能力包</span><span class="xd-sub">UseFeature，清单声明依赖</span></div>
        </div>
      </div>
      <span class="xd-arrow is-left" />
      <div class="xd-col core">
        <div class="xd-box is-brand"><span class="xd-title">微内核</span><span class="xd-sub">宿主 · 能力图谱 · 执行管道 · 诊断 · 安全原语 · 操作契约 · 插件抽象</span></div>
        <span class="xd-note">原语层在它之下，跨大版本不破坏</span>
      </div>
      <span class="xd-arrow" />
      <div class="xd-col xd-fill">
        <div class="xd-group">
          <span class="xd-group-label">插件</span>
          <div class="xd-row">
            <span class="xd-tag">进程内</span>
            <span class="xd-tag">进程外</span>
            <span class="xd-tag">Wasm</span>
          </div>
        </div>
        <div class="xd-group">
          <span class="xd-group-label">协议</span>
          <div class="xd-row tags">
            <span class="xd-tag is-brand">HTTP</span>
            <span class="xd-tag is-brand">gRPC</span>
            <span class="xd-tag is-brand">MCP</span>
            <span class="xd-tag is-brand">CloudEvents</span>
            <span class="xd-tag is-brand">Webhook</span>
            <span class="xd-tag is-brand">命令行</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.core {
  width: 240px;
  align-items: center;
}

.tags {
  flex-wrap: wrap;
}
</style>
