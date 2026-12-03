<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const keepers = ["InMemory：有上限的最小堆", "RabbitMQ：TTL 档位队列", "Kafka：档位延迟主题", "Redis：与流同槽的有序集合"];
</script>

<template>
  <XdFigure caption="排期经 IMessageScheduler 交给 Provider 保管，不早于 NotBefore 进入主题，之后与直接发布的消息走同一条投递路径" :min-width="860">
    <div class="xd-row is-top">
      <div class="xd-box">
        <span class="xd-title">IMessageScheduler</span>
        <span class="xd-sub">ScheduleAsync(topic,</span>
        <span class="xd-sub">ScheduledMessage(envelope, NotBefore))</span>
      </div>
      <span class="xd-arrow mid" />
      <div class="xd-col is-center">
        <div class="xd-box">
          <span class="xd-title">DirectScheduler</span>
          <span class="xd-sub">直接交给 Provider</span>
        </div>
        <div class="xd-box is-muted">
          <span class="xd-title">OutboxScheduler</span>
          <span class="xd-sub">装了发件箱：随事务写进发件箱表</span>
        </div>
      </div>
      <span class="xd-arrow mid" />
      <div class="xd-col is-center">
        <div class="xd-box is-brand">
          <span class="xd-title">IDelayedMessageBroker</span>
          <span class="xd-sub">Provider 保管到期前的消息</span>
        </div>
        <div class="xd-col">
          <span v-for="keeper in keepers" :key="keeper" class="xd-tag">{{ keeper }}</span>
        </div>
      </div>
      <span class="xd-arrow-label mid">到期<span class="xd-arrow" /></span>
      <div class="xd-box">
        <span class="xd-title">主题</span>
        <span class="xd-sub">此后与发布的消息相同：</span>
        <span class="xd-sub">订阅方式 · 重试 · 死信</span>
      </div>
      <span class="xd-arrow mid" />
      <div class="xd-box">
        <span class="xd-title">IMessageHandler</span>
        <span class="xd-sub">到期检查，不保证准点</span>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.mid {
  align-self: center;
}
</style>
