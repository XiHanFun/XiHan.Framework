<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="发布方经 IMessagePublisher 把信封交给代理，代理按订阅投递，派发器把每条投递变成一次经完整管道的内核调用" :min-width="860">
    <div class="xd-row is-top">
      <div class="xd-group">
        <span class="xd-group-label">发布方</span>
        <div class="xd-col is-center">
          <div class="xd-box">
            <span class="xd-title">操作 · 处理器 · 作业</span>
            <span class="xd-sub">构造 MessageEnvelope</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-brand">
            <span class="xd-title">IMessagePublisher</span>
            <span class="xd-sub">DirectPublisher · OutboxPublisher</span>
            <span class="xd-sub">补齐租户、追踪等扩展</span>
          </div>
        </div>
      </div>
      <div class="xd-col is-center mid">
        <span class="xd-arrow-label">主题<span class="xd-arrow" /></span>
      </div>
      <div class="xd-col is-center mid">
        <div class="xd-box">
          <span class="xd-title">IMessageBroker</span>
          <span class="xd-sub">InMemory · RabbitMQ · Kafka · Redis</span>
          <span class="xd-sub">至少一次 · 重试 · 死信</span>
        </div>
      </div>
      <div class="xd-col is-center mid">
        <span class="xd-arrow-label">投递<span class="xd-arrow" /></span>
      </div>
      <div class="xd-group">
        <span class="xd-group-label">订阅方：每条消息一个新作用域</span>
        <div class="xd-col is-center">
          <div class="xd-box">
            <span class="xd-title">MessageDispatcher</span>
            <span class="xd-sub">信封扩展 → 调用上下文</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box">
            <span class="xd-title">执行管道</span>
            <span class="xd-sub">Ingress … Transaction · Handle … Egress</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-brand">
            <span class="xd-title">IMessageHandler</span>
            <span class="xd-sub">HandleAsync(delivery, context)</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.mid {
  align-self: center;
}
</style>
