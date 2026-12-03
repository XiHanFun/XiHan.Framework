<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="ApiVersion 为 Auto 时每个地址第一次用到先探测一次，结果按地址记住；之后 v1 长轮询监听，v3 取一次比较 MD5" :min-width="800">
    <div class="xd-col">
      <div class="xd-row">
        <div class="xd-box is-brand">
          <span class="xd-title">探测（不带凭据）</span>
          <span class="xd-sub"><code>GET &lt;上下文路径&gt;/v3/admin/core/state/liveness</code></span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title">404 → v1</span>
            <span class="xd-sub">Nacos 1.x、2.x</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">2xx 且是 <code>{code, …}</code> 信封 → v3</span>
            <span class="xd-sub">Nacos 3.x</span>
          </div>
          <div class="xd-box is-muted is-left">
            <span class="xd-title">别的应答或连不上</span>
            <span class="xd-sub">这一次换下一个地址，不记住，下次再探测</span>
          </div>
        </div>
      </div>
      <div class="xd-grid" style="--xd-cols: 2">
        <div class="xd-group">
          <span class="xd-group-label">v1</span>
          <div class="xd-col">
            <div class="xd-box is-left">
              <span class="xd-title">已知版本非空：长轮询监听</span>
              <span class="xd-sub"><code>POST /v1/cs/configs/listener</code>，窗口 <code>LongPollTimeout</code></span>
            </div>
            <div class="xd-row">
              <div class="xd-box xd-fill is-left">
                <span class="xd-title">报告变化</span>
                <span class="xd-sub"><code>GET /v1/cs/configs</code> 取整份</span>
              </div>
              <div class="xd-box xd-fill is-muted is-left">
                <span class="xd-title">窗口到期</span>
                <span class="xd-sub">返回无值</span>
              </div>
            </div>
          </div>
        </div>
        <div class="xd-group">
          <span class="xd-group-label">v3</span>
          <div class="xd-col">
            <div class="xd-box is-left">
              <span class="xd-title">每次都取一次</span>
              <span class="xd-sub"><code>GET /v3/client/cs/config</code></span>
            </div>
            <div class="xd-row">
              <div class="xd-box xd-fill is-left">
                <span class="xd-title">MD5 不同</span>
                <span class="xd-sub">返回新文档</span>
              </div>
              <div class="xd-box xd-fill is-muted is-left">
                <span class="xd-title">MD5 相同</span>
                <span class="xd-sub">返回无值，不阻塞</span>
              </div>
            </div>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
