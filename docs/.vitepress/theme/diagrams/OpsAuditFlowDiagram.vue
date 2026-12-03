<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const inner = ["Resilience", "Authenticate", "Tenant", "Authorize", "Validate", "…", "Handle"];
</script>

<template>
  <XdFigure caption="审计中间件包住 Observe 之后的全部阶段：调用结束时按规则生成事件，写进有界的接收器，再由查询契约分页读回" :min-width="820">
    <div class="xd-col">
      <div class="xd-row">
        <div class="xd-box is-muted">
          <span class="xd-title">调用进入</span>
          <span class="xd-sub">HTTP · gRPC · MCP · 命令行 · 消息 · 作业 · 插件</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box">
          <span class="xd-title">Ingress</span>
          <span class="xd-sub">可选：应用的中间件读 <code>InvocationOrigin</code> 写进细节</span>
        </div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-group is-brand">
        <span class="xd-group-label">Observe 阶段</span>
        <div class="xd-row">
          <div class="xd-box">
            <span class="xd-title">ObserveMiddleware</span>
            <span class="xd-sub">阶段开头：Span、指标、异常转结果</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box is-brand">
            <span class="xd-title">AuditMiddleware</span>
            <span class="xd-sub">阶段末尾：等后面全部执行完再决定记不记</span>
          </div>
        </div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-group">
        <span class="xd-group-label">AuditMiddleware 之内的阶段：拒绝与失败都以结果的形式回到它</span>
        <div class="xd-row">
          <template v-for="(stage, index) in inner" :key="stage">
            <div class="xd-box stage" :class="{ 'is-brand': stage === 'Handle' }">{{ stage }}</div>
            <span v-if="index < inner.length - 1" class="xd-arrow short" />
          </template>
        </div>
        <div class="xd-note hint">处理器里：<code>SetAuditAction</code> · <code>SetAuditResource</code> · <code>AddAuditDetail</code></div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-row is-top">
        <div class="xd-box is-left decide">
          <span class="xd-title">调用结束后构造 AuditEvent</span>
          <span class="xd-sub">动作：显式声明，或按 Selection / Exclude 选出的操作 ID</span>
          <span class="xd-sub">结果：管道写入的 → 抛出的 → 视为成功</span>
          <span class="xd-sub">主体、租户：安全上下文，必要时回退 Baggage</span>
        </div>
        <span class="xd-arrow-label">
          <span>WriteAsync</span>
          <span class="xd-arrow" />
          <span>不带取消令牌</span>
        </span>
        <div class="xd-col">
          <div class="xd-box">
            <span class="xd-title">IAuditSink</span>
            <span class="xd-sub">有界、不阻塞、不抛出</span>
          </div>
          <div class="xd-row">
            <span class="xd-tag">InMemory：环形缓冲</span>
            <span class="xd-tag">Database：队列 → 批量落库</span>
          </div>
        </div>
        <span class="xd-arrow-label">
          <span>QueryAsync</span>
          <span class="xd-arrow is-left" />
          <span>按条件分页</span>
        </span>
        <div class="xd-box is-muted">
          <span class="xd-title">IAuditTrail</span>
          <span class="xd-sub">管理界面、统计、排障</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.stage {
  padding: 6px 8px;
  font-family: var(--vp-font-family-mono);
  font-size: 12px;
}

.short {
  width: 18px;
}

.hint {
  margin-top: 8px;
  text-align: center;
}

.decide {
  max-width: 300px;
}
</style>
