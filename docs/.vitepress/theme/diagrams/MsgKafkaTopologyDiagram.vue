<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const groups = [
  { name: "xihan", note: "竞争订阅 · 最早位点起 · 投递完成才提交", brand: true, muted: false },
  { name: "xihan@<实例标识>", note: "广播订阅 · 每实例一组 · 最新位点起 · 不提交", brand: false, muted: false },
  { name: "xihan.replay.<随机后缀>", note: "重放 · 从 since 读到高水位 · 不提交", brand: false, muted: true },
];
</script>

<template>
  <XdFigure caption="一个 Kafka 主题被几个消费组各读一遍：竞争订阅的组在实例间分摊分区，广播订阅每个实例一个组，重放用临时组；死信与延迟各是另外的主题" :min-width="860">
    <div class="xd-col">
      <div class="xd-row is-top">
        <div class="xd-box mid">
          <span class="xd-title">幂等生产者</span>
          <span class="xd-sub">acks=all</span>
          <span class="xd-sub">键 = xihankey</span>
        </div>
        <span class="xd-arrow mid" />
        <div class="xd-group">
          <span class="xd-group-label">主题 xihan.orders</span>
          <div class="xd-col">
            <div v-for="partition in ['分区 0', '分区 1', '分区 2']" :key="partition" class="xd-layer">
              <span class="xd-layer-name">{{ partition }}</span>
              <span class="xd-layer-body">按发布顺序追加，保留到 retention.ms</span>
            </div>
          </div>
        </div>
        <span class="xd-arrow mid" />
        <div class="xd-col">
          <div v-for="group in groups" :key="group.name" class="xd-box is-left" :class="{ 'is-brand': group.brand, 'is-muted': group.muted }">
            <span class="xd-title">消费组 {{ group.name }}</span>
            <span class="xd-sub">{{ group.note }}</span>
          </div>
        </div>
      </div>
      <div class="xd-row">
        <span class="xd-note">另外的主题：</span>
        <span class="xd-tag">xihan.orders.dlq：竞争订阅用完次数</span>
        <span class="xd-tag">xihan._delay.&lt;毫秒数&gt;：延迟档位，消费组 xihan:delay</span>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.mid {
  align-self: center;
}
</style>
