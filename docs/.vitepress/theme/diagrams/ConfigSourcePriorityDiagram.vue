<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="WebApplication.CreateBuilder 与 Host.CreateApplicationBuilder 的配置源叠放次序：上面的覆盖下面的同名键" :min-width="640">
    <div class="xd-row is-top">
      <div class="xd-col priority">
        <span class="xd-note">高</span>
        <span class="priority-bar" />
        <span class="xd-note">低</span>
      </div>
      <div class="xd-col xd-fill">
        <div class="xd-layer">
          <span class="xd-layer-name">应用加入的源</span>
          <span class="xd-layer-body"><code>AddXiHanRemoteConfiguration</code>、<code>AddXiHanSecrets</code> 等，后加入的在上</span>
        </div>
        <div class="xd-layer">
          <span class="xd-layer-name">命令行参数</span>
          <span class="xd-layer-body"><code>--XiHan:Kernel:StopTimeoutSeconds=25</code></span>
        </div>
        <div class="xd-layer">
          <span class="xd-layer-name">环境变量</span>
          <span class="xd-layer-body"><code>XiHan__Kernel__StopTimeoutSeconds=25</code></span>
        </div>
        <div class="xd-layer">
          <span class="xd-layer-name">用户机密</span>
          <span class="xd-layer-body">只在 Development 环境</span>
        </div>
        <div class="xd-layer is-brand">
          <span class="xd-layer-name">挂载目录</span>
          <span class="xd-layer-body"><code>XIHAN_CONFIG_PATH</code> 下的 <code>appsettings.json</code> 在前，其余 <code>*.json</code> 按文件名序数在后</span>
        </div>
        <div class="xd-layer">
          <span class="xd-layer-name">环境文件</span>
          <span class="xd-layer-body"><code>appsettings.{环境}.json</code></span>
        </div>
        <div class="xd-layer">
          <span class="xd-layer-name">基础文件</span>
          <span class="xd-layer-body"><code>appsettings.json</code></span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.priority {
  align-items: center;
  align-self: stretch;
  width: 24px;
}

.priority-bar {
  flex: 1 1 auto;
  width: 2px;
  background-color: var(--vp-c-brand-1);
}
</style>
