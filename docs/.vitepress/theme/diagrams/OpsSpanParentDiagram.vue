<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="xihan.invoke 按三条规则依次选父级：同一 trace 的当前 Activity、上游 traceparent，都没有时自己做链路的根" :min-width="760">
    <div class="xd-col">
      <div class="xd-row">
        <div class="xd-box is-left question">
          <span class="xd-title">当前 Activity 与调用同一 trace，且有采样决定？</span>
          <span class="xd-sub">如 ASP.NET Core 的请求 Span、外层调用的 Span</span>
        </div>
        <span class="xd-arrow-label"><span>是</span><span class="xd-arrow" /></span>
        <div class="xd-box is-brand answer">
          <span class="xd-title">做它的子 Span</span>
          <span class="xd-sub">采样随它</span>
        </div>
      </div>
      <span class="xd-arrow is-down left" />
      <div class="xd-row">
        <div class="xd-box is-left question">
          <span class="xd-title">调用上下文带上游 traceparent 的标志？</span>
          <span class="xd-sub">HTTP 头、消息信封、插件回调的元数据</span>
        </div>
        <span class="xd-arrow-label"><span>是</span><span class="xd-arrow" /></span>
        <div class="xd-box is-brand answer">
          <span class="xd-title">以上游为远端父级</span>
          <span class="xd-sub">上游「不采样」就不采样</span>
        </div>
      </div>
      <span class="xd-arrow is-down left" />
      <div class="xd-row">
        <div class="xd-box is-left question">
          <span class="xd-title">都没有</span>
          <span class="xd-sub">命令行、作业这类没有上游的入口</span>
        </div>
        <span class="xd-arrow-label"><span>　</span><span class="xd-arrow" /></span>
        <div class="xd-box is-brand answer">
          <span class="xd-title">做链路的根</span>
          <span class="xd-sub">trace-id 用调用上下文的，按 <code>SamplingRatio</code> 采样</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.question {
  width: 340px;
}

.answer {
  width: 260px;
}

.left {
  align-self: flex-start;
  margin-left: 160px;
}
</style>
