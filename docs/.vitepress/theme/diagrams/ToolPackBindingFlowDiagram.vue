<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="同一个绑定名在两类环境里来源不同：Kubernetes 读挂载的 Secret 目录，Compose 与 Aspire 读环境变量；内核统一解析成绑定值交给 Provider，应用代码不变" :min-width="880">
    <div class="xd-row">
      <div class="xd-col">
        <div class="xd-group">
          <span class="xd-group-label">Kubernetes（Kustomize 产物）</span>
          <div class="xd-box is-left">
            <span class="xd-title">Secret &lt;name&gt;-&lt;绑定名&gt;</span>
            <span class="xd-sub">键 type、uri，可加凭据键</span>
            <span class="xd-sub">挂到 /bindings/&lt;绑定名&gt;/</span>
            <span class="xd-sub">SERVICE_BINDING_ROOT=/bindings</span>
          </div>
        </div>
        <div class="xd-group">
          <span class="xd-group-label">Compose 与 Aspire 产物</span>
          <div class="xd-box is-left">
            <span class="xd-title">环境变量</span>
            <span class="xd-sub">XiHan__Bindings__&lt;绑定名&gt;__type</span>
            <span class="xd-sub">XiHan__Bindings__&lt;绑定名&gt;__value</span>
            <span class="xd-sub">blob 另有 __accessKey、__secretKey</span>
          </div>
        </div>
      </div>
      <span class="xd-arrow is-long" />
      <div class="xd-box is-brand is-left">
        <span class="xd-title">内核 BindingResolver</span>
        <span class="xd-sub">先读目录来源，再读配置节</span>
        <span class="xd-sub">XiHan:Bindings:&lt;绑定名&gt;</span>
        <span class="xd-sub">同名时配置整体覆盖目录</span>
      </div>
      <span class="xd-arrow" />
      <div class="xd-box is-left">
        <span class="xd-title">绑定值</span>
        <span class="xd-sub">名字 · 类型 · 主值 · 属性</span>
      </div>
      <span class="xd-arrow" />
      <div class="xd-box is-left">
        <span class="xd-title">Provider</span>
        <span class="xd-sub">按清单声明的绑定名取值，</span>
        <span class="xd-sub">如 Caching.Redis 读 cache</span>
      </div>
    </div>
  </XdFigure>
</template>
