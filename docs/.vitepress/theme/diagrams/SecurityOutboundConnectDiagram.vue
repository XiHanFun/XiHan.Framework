<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="检查放在建立连接的那一刻：解析一次、按实际 IP 过滤、连的就是检查过的地址，重定向的目标同样经过连接回调" :min-width="820">
    <div class="xd-col is-center">
      <div class="xd-row">
        <div class="xd-box is-muted">
          <span class="xd-title">HttpClient 的新连接</span>
          <span class="xd-sub">含 3xx 重定向的目标</span>
        </div>
        <span class="xd-arrow-label">ConnectCallback<span class="xd-arrow is-long" /></span>
        <div class="xd-box is-brand">
          <span class="xd-title">ConnectAsync(host, port)</span>
          <span class="xd-sub">非 HTTP 的连接直接调它</span>
        </div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-box wide">
        <span class="xd-title">解析主机名一次</span>
        <span class="xd-sub">解析不到地址：SocketException（HostNotFound）</span>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-row">
        <div class="xd-box">
          <span class="xd-title">主机名在 AllowedHosts 里</span>
          <span class="xd-sub">不看解析结果，全部地址可连</span>
        </div>
        <span class="xd-tag">或</span>
        <div class="xd-box">
          <span class="xd-title">逐个 IsAllowed 过滤</span>
          <span class="xd-sub">只留下允许的地址</span>
        </div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-grid" style="--xd-cols: 3">
        <div class="xd-box is-muted">
          <span class="xd-title">全部被拒绝</span>
          <span class="xd-sub">Warning 日志带主机、端口与解析出的地址；抛 OutboundAddressDeniedException，不发起连接</span>
        </div>
        <div class="xd-box">
          <span class="xd-title">一部分被拒绝</span>
          <span class="xd-sub">Debug 日志，只连其余的</span>
        </div>
        <div class="xd-box">
          <span class="xd-title">全部允许</span>
          <span class="xd-sub">照常连接</span>
        </div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-box is-brand wide">
        <span class="xd-title">按顺序逐个连接</span>
        <span class="xd-sub">返回连好的 Socket；都连不上时最后一个 SocketException 原样抛出</span>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.wide {
  width: 460px;
}
</style>
