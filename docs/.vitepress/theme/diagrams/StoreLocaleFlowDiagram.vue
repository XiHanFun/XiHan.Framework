<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="调用方的语言在 Ingress 写进 Baggage，内核按它协商出启用的区域并装进 MessageScope；调用链里 key.L() 当场翻译，Error 只带键与参数、到 Egress 才翻译" :min-width="800">
    <div class="xd-col">
      <div class="xd-row is-top">
        <div class="xd-group">
          <span class="xd-group-label">Ingress</span>
          <div class="xd-col">
            <span class="xd-tag">HTTP：baggage 头的 xihan.locale，没有时 Accept-Language</span>
            <span class="xd-tag">命令行：--locale</span>
            <span class="xd-tag">消息信封：扩展属性 xihanlocale</span>
          </div>
        </div>
        <span class="xd-arrow-label">写入<span class="xd-arrow" /></span>
        <div class="xd-box">
          <span class="xd-title">Baggage</span>
          <span class="xd-sub"><code>xihan.locale</code></span>
        </div>
        <span class="xd-arrow-label">Negotiate<span class="xd-arrow" /></span>
        <div class="xd-box is-brand">
          <span class="xd-title">MessageScope.Use</span>
          <span class="xd-sub">内核每次调用装入</span>
          <span class="xd-sub">解析器 + 协商后的启用区域</span>
        </div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-grid" style="--xd-cols: 2">
        <div class="xd-group">
          <span class="xd-group-label">调用链内</span>
          <div class="xd-col">
            <div class="xd-box is-left">
              <span class="xd-title"><code>key.L(("id", id))</code></span>
              <span class="xd-sub">按当前区域取模板、格式化，得到字符串</span>
            </div>
            <span class="xd-note">调用方没给语言、或不在调用链里（启动代码、后台线程）时用默认区域</span>
          </div>
        </div>
        <div class="xd-group is-brand">
          <span class="xd-group-label">失败的结果</span>
          <div class="xd-col">
            <div class="xd-box is-left">
              <span class="xd-title"><code>Error.NotFound(code, key, args)</code></span>
              <span class="xd-sub">只携带消息键与参数，跨进程原样传递</span>
            </div>
            <span class="xd-arrow is-down" />
            <div class="xd-box is-left is-brand">
              <span class="xd-title">Egress：Problem Details</span>
              <span class="xd-sub">detail 与字段 errors 译成调用方语言</span>
              <span class="xd-sub">响应头 Content-Language</span>
            </div>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
