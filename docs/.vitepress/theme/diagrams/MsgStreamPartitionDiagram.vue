<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const partitions = [
  { name: "分区 0", items: ["A·1", "A·2", "A·3"] },
  { name: "分区 1", items: ["B·1", "B·2"] },
  { name: "分区 2", items: ["C·1", "C·2", "C·3"] },
];
</script>

<template>
  <XdFigure caption="同一分区键的消息进同一分区、按发布顺序排成日志；消费组按分区分给实例并提交位点，重放用独立的临时消费组从某个时刻读起" :min-width="860">
    <div class="xd-row is-top">
      <div class="xd-col is-center mid">
        <div class="xd-box">
          <span class="xd-title">发布方</span>
          <span class="xd-sub">信封扩展 xihankey</span>
          <span class="xd-sub">订单 A、B、C 的事件</span>
        </div>
      </div>
      <span class="xd-arrow-label mid">按键选分区<span class="xd-arrow" /></span>
      <div class="xd-group">
        <span class="xd-group-label">Kafka 主题 xihan.orders（只追加的日志）</span>
        <div class="xd-col">
          <div v-for="partition in partitions" :key="partition.name" class="xd-layer">
            <span class="xd-layer-name">{{ partition.name }}</span>
            <span class="xd-layer-body">
              <span v-for="item in partition.items" :key="item" class="xd-tag">{{ item }}</span>
              <span class="xd-note">→ 新消息追加</span>
            </span>
          </div>
        </div>
      </div>
      <span class="xd-arrow mid" />
      <div class="xd-col">
        <div class="xd-group is-brand">
          <span class="xd-group-label">消费组 xihan（竞争订阅）</span>
          <div class="xd-col">
            <div class="xd-box is-brand">
              <span class="xd-title">实例 1</span>
              <span class="xd-sub">分区 0、1 · 原位重试</span>
            </div>
            <div class="xd-box is-brand">
              <span class="xd-title">实例 2</span>
              <span class="xd-sub">分区 2 · 投递完成才提交位点</span>
            </div>
          </div>
        </div>
        <div class="xd-box is-muted">
          <span class="xd-title">重放：xihan.replay.&lt;随机后缀&gt;</span>
          <span class="xd-sub">从时刻 since 读到调用时的高水位</span>
          <span class="xd-sub">不提交位点，不影响正常消费</span>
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
