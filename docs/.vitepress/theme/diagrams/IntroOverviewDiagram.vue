<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="框架全貌：调用从各协议进入同一个内核、穿过同一条管道，业务只经子系统抽象访问实现；规范与多语言 SDK 让别的语言也能写插件与远程 Provider" :min-width="860">
    <div class="xd-row is-top">
      <div class="xd-col xd-fill">
        <div class="xd-group">
          <span class="xd-group-label">宿主与协议</span>
          <div class="xd-row tags">
            <span class="xd-tag is-brand">HTTP · OpenAPI</span>
            <span class="xd-tag is-brand">gRPC</span>
            <span class="xd-tag is-brand">MCP</span>
            <span class="xd-tag is-brand">CloudEvents</span>
            <span class="xd-tag is-brand">Webhook</span>
            <span class="xd-tag is-brand">命令行</span>
            <span class="xd-tag">消息 · 作业 · 插件回调</span>
          </div>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box is-brand">
          <span class="xd-title">内核：能力图谱 + 十一阶段执行管道 + 操作契约</span>
          <span class="xd-sub">Ingress · Observe · Resilience · Authenticate · Tenant · Authorize · Validate · Idempotency · Transaction · Handle · Egress</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-group">
          <span class="xd-group-label">子系统抽象</span>
          <div class="xd-row tags">
            <span class="xd-tag">持久化</span>
            <span class="xd-tag">缓存与锁</span>
            <span class="xd-tag">消息</span>
            <span class="xd-tag">安全</span>
            <span class="xd-tag">多租户</span>
            <span class="xd-tag">本地化</span>
            <span class="xd-tag">调度</span>
            <span class="xd-tag">工作流</span>
            <span class="xd-tag">对象存储</span>
            <span class="xd-tag">审计</span>
            <span class="xd-tag">可观测性</span>
            <span class="xd-tag">AI</span>
          </div>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-row">
          <div class="xd-box xd-fill"><span class="xd-title">默认实现</span><span class="xd-sub">InMemory · FileSystem，零外部设施</span></div>
          <span class="xd-note">或</span>
          <div class="xd-box xd-fill"><span class="xd-title">Provider</span><span class="xd-sub">EF Core · SqlSugar · Redis · RabbitMQ · Kafka · S3 · JWT …</span></div>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box is-muted"><span class="xd-title">原语层 Primitives</span><span class="xd-sub">Result · Error · Maybe · 调用上下文 · 清单模型，跨大版本不破坏</span></div>
      </div>
      <div class="xd-group side">
        <span class="xd-group-label">规范与生态</span>
        <div class="xd-col">
          <div class="xd-box"><span class="xd-title">XiHan Spec</span><span class="xd-sub">RFC · 清单 Schema · 一致性向量</span></div>
          <div class="xd-box"><span class="xd-title">六种语言 SDK</span><span class="xd-sub">Go · TypeScript · Rust · Java · Python · PHP</span></div>
          <div class="xd-box"><span class="xd-title">插件</span><span class="xd-sub">进程内 · 进程外 · Wasm</span></div>
          <div class="xd-box"><span class="xd-title">工具链</span><span class="xd-sub">源生成器 · 分析器 · 一致性套件 · xihan 工具</span></div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.tags {
  flex-wrap: wrap;
}

.side {
  width: 220px;
}
</style>
