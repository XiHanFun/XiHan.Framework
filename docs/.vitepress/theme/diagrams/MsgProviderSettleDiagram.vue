<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const actions = [
  { disposition: "Complete", action: "确认原消息" },
  { disposition: "Retry", action: "以尝试号加一写回所消费的队列（或原位再试），得到确认后确认原消息" },
  { disposition: "DeadLetter", action: "写进 <主题><DeadLetterSuffix>，得到确认后确认原消息" },
  { disposition: "Discard", action: "确认原消息（广播订阅不进死信）" },
  { disposition: "Abandon", action: "什么都不做，靠代理计数的退回这一次" },
];
</script>

<template>
  <XdFigure caption="自写 Provider 的消费循环只做收发与了结：解码交给 CloudEventsFormat，等服务状态、派发与归类交给 MessageDeliveryAttempt，再把了结方式翻译成代理上的动作" :min-width="780">
    <div class="xd-col is-center">
      <div class="xd-row">
        <div class="xd-box">
          <span class="xd-title">代理客户端</span>
          <span class="xd-sub">收到字节与尝试号</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box">
          <span class="xd-title">CloudEventsFormat.Decode</span>
          <span class="xd-sub">解不开走 Undecodable</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box is-brand">
          <span class="xd-title">MessageDeliveryAttempt.RunAsync</span>
          <span class="xd-sub">等服务状态 · 派发 · 归类</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box">
          <span class="xd-title">DeliveryDisposition</span>
          <span class="xd-sub">了结方式</span>
        </div>
      </div>
      <table class="xd-table">
        <thead>
          <tr>
            <th>了结方式</th>
            <th>Provider 在代理上做什么</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="item in actions" :key="item.disposition">
            <td><code>{{ item.disposition }}</code></td>
            <td>{{ item.action }}</td>
          </tr>
        </tbody>
      </table>
    </div>
  </XdFigure>
</template>
