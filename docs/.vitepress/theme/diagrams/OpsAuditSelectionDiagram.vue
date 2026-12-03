<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="AuditMiddleware 在调用结束时依次判定：先找动作，再看成功的调用要不要记，最后写进接收器" :min-width="760">
    <div class="xd-row is-top">
      <div class="xd-col step">
        <div class="xd-box is-brand">
          <span class="xd-title">调用过 SetAuditAction？</span>
        </div>
        <span class="xd-note">是：动作 = 显式动作，跳过下面两步</span>
        <span class="xd-arrow is-down" />
        <div class="xd-box">
          <span class="xd-title">是操作调用？</span>
          <span class="xd-sub">上下文里有操作描述</span>
        </div>
        <span class="xd-note">否：不记（端点、消息、作业）</span>
        <span class="xd-arrow is-down" />
        <div class="xd-box">
          <span class="xd-title">Selection 选中？</span>
          <span class="xd-sub"><code>All</code> 全选 · <code>Protected</code> 有 Permission 或 Policy · <code>None</code> 不选</span>
        </div>
        <span class="xd-note">否：不记</span>
        <span class="xd-arrow is-down" />
        <div class="xd-box">
          <span class="xd-title">命中 Exclude？</span>
          <span class="xd-sub">精确 ID 或 <code>*</code> 结尾的前缀，按序数比较</span>
        </div>
        <span class="xd-note">是：不记；否：动作 = 操作 ID</span>
      </div>
      <span class="xd-arrow is-long" />
      <div class="xd-col step">
        <div class="xd-box">
          <span class="xd-title">定结果</span>
          <span class="xd-sub">管道已写入的 → 抛出的取消或异常 → 视为成功</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box">
          <span class="xd-title">成功且 IncludeSuccesses = false？</span>
        </div>
        <span class="xd-note">是：不记（显式动作同样适用）</span>
        <span class="xd-arrow is-down" />
        <div class="xd-box is-brand">
          <span class="xd-title">IAuditSink.WriteAsync</span>
          <span class="xd-sub">抛出只记 Error 日志，不改调用结果</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.step {
  width: 320px;
  align-items: stretch;
}

.step .xd-note {
  text-align: center;
}

.step .xd-arrow.is-down {
  align-self: center;
}
</style>
