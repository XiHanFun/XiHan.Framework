<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="内存代理为每个被订阅的主题建一条有界通道和一个消费循环，失败的投递重新排到队尾，用完次数的进有界死信列表；没人订阅的主题直接丢弃" :min-width="820">
    <div class="xd-row is-top">
      <div class="xd-col is-center mid">
        <div class="xd-box">
          <span class="xd-title">PublishAsync</span>
          <span class="xd-sub">满了返回 MESSAGING_UNAVAILABLE_002</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box is-muted">
          <span class="xd-title">没人订阅的主题</span>
          <span class="xd-sub">丢弃，记 Debug 日志</span>
        </div>
      </div>
      <span class="xd-arrow mid" />
      <div class="xd-group xd-fill">
        <span class="xd-group-label">一个进程</span>
        <div class="xd-col">
          <div class="xd-row">
            <div class="xd-box is-brand">
              <span class="xd-title">主题通道</span>
              <span class="xd-sub">容量 MaxQueuedMessages</span>
            </div>
            <span class="xd-arrow" />
            <div class="xd-box">
              <span class="xd-title">消费循环</span>
              <span class="xd-sub">每主题一个，串行</span>
            </div>
            <span class="xd-arrow" />
            <div class="xd-box">
              <span class="xd-title">MessageDispatcher</span>
              <span class="xd-sub">经管道执行处理器</span>
            </div>
          </div>
          <div class="xd-row">
            <span class="xd-tag">失败未到上限：尝试号加一，排到队尾</span>
            <span class="xd-tag">竞争用完次数：进死信列表（有界，丢最旧）</span>
            <span class="xd-tag">广播用完次数：丢弃</span>
          </div>
          <div class="xd-row">
            <div class="xd-box is-muted">
              <span class="xd-title">InMemoryMessageScheduler</span>
              <span class="xd-sub">最小堆 + 计时器，到期按主题成批写进通道</span>
            </div>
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
