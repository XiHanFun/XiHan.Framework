<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const layers = [
  { name: "应用一侧", body: ["MessageEnvelope", "IMessagePublisher", "IMessageScheduler", "IMessageHandler", "AddMessageHandler", "AddDomainEvent"], brand: false },
  { name: "框架一侧", body: ["MessageDispatcher", "MessagingRegistration", "MessagingRuntime", "MessageDeliveryAttempt", "CloudEventsFormat", "OutboxFeature"], brand: false },
  { name: "Provider 契约", body: ["IMessageBroker", "IMessageReplayer", "IDelayedMessageBroker"], brand: false },
  { name: "Provider 包", body: ["Messaging.InMemory", "Messaging.RabbitMQ", "Messaging.Kafka", "Messaging.Redis"], brand: true },
];
</script>

<template>
  <XdFigure caption="业务代码只用应用一侧的类型；框架一侧负责派发与启停；Provider 包实现契约，换哪个都不动业务代码" :min-width="760">
    <div class="xd-row is-top">
      <div class="xd-group xd-fill">
        <span class="xd-group-label">Messaging.Abstractions</span>
        <div class="xd-col">
          <div v-for="layer in layers.slice(0, 3)" :key="layer.name" class="xd-layer">
            <span class="xd-layer-name">{{ layer.name }}</span>
            <span class="xd-layer-body">
              <span v-for="item in layer.body" :key="item" class="xd-tag">{{ item }}</span>
            </span>
          </div>
        </div>
      </div>
    </div>
    <div class="xd-col is-center">
      <span class="xd-arrow-label">实现<span class="xd-arrow is-up" /></span>
      <div class="xd-layer is-brand wide">
        <span class="xd-layer-name">{{ layers[3].name }}</span>
        <span class="xd-layer-body">
          <span v-for="item in layers[3].body" :key="item" class="xd-tag is-brand">{{ item }}</span>
        </span>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.wide {
  align-self: stretch;
}
</style>
