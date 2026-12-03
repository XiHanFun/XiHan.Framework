<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const steps = [
  { title: "来源过滤", sub: "不放行 403，不读请求体" },
  { title: "大小上限", sub: "超过 400，不进存储" },
  { title: "写入存储", sub: "IInboundWebhookStore" },
  { title: "验签", sub: "VerifyAsync" },
  { title: "派发", sub: "DispatchAsync：调哪个操作" },
  { title: "调用操作", sub: "服务身份 · 完整管道" },
  { title: "应答", sub: "WriteAckAsync：按对方格式" },
];
</script>

<template>
  <XdFigure caption="入站 Webhook 的处理顺序：原始报文先存下再验签，验签与处理的结果回写存储；重放从存储取出报文，从验签开始再走一遍" :min-width="900">
    <div class="xd-col">
      <div class="xd-row">
        <template v-for="(step, index) in steps" :key="step.title">
          <span v-if="index > 0" class="xd-arrow" />
          <div class="xd-box" :class="{ 'is-brand': step.title === '验签' }">
            <span class="xd-title">{{ step.title }}</span>
            <span class="xd-sub">{{ step.sub }}</span>
          </div>
        </template>
      </div>
      <div class="xd-row">
        <div class="xd-box is-muted">
          <span class="xd-title">重放</span>
          <span class="xd-sub"><code>WebhookReplayer.ReplayAsync(ids)</code>：取出存下的原始报文，重新验签、派发、调用，逐项给出结果</span>
        </div>
      </div>
      <span class="xd-note">同一笔回调可能因对方重试、后台处理与重放被处理多次，被调用的操作必须幂等</span>
    </div>
  </XdFigure>
</template>
