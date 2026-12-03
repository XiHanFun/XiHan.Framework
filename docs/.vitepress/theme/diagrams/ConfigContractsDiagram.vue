<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="两个 Provider 契约各配一个配置源，实现经它们并入 IConfiguration，并用一致性套件验证" :min-width="820">
    <div class="xd-row">
      <div class="xd-col">
        <div class="xd-row">
          <div class="xd-box is-left">
            <span class="xd-title">Provider</span>
            <span class="xd-sub"><code>Configuration.Nacos</code></span>
            <span class="xd-sub">或应用自己实现</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box is-brand">
            <span class="xd-title"><code>IRemoteConfigurationClient</code></span>
            <span class="xd-sub"><code>configuration.remote@1</code></span>
            <span class="xd-tag">RemoteConfigurationClientConformance</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box">
            <span class="xd-title"><code>AddXiHanRemoteConfiguration</code></span>
            <span class="xd-sub">按命名空间取整份文档，轮询重载</span>
          </div>
        </div>
        <div class="xd-row">
          <div class="xd-box is-left">
            <span class="xd-title">Provider</span>
            <span class="xd-sub">框架不带实现</span>
            <span class="xd-sub">应用按密钥来源实现</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box is-brand">
            <span class="xd-title"><code>ISecretStore</code></span>
            <span class="xd-sub"><code>configuration.secrets@1</code></span>
            <span class="xd-tag">SecretStoreConformance</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box">
            <span class="xd-title"><code>AddXiHanSecrets</code></span>
            <span class="xd-sub">配置键 → 密钥名，批量读取</span>
          </div>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-box is-brand">
        <span class="xd-title"><code>IConfiguration</code></span>
        <span class="xd-sub"><code>IOptionsMonitor&lt;T&gt;</code></span>
        <span class="xd-sub">资源绑定、框架选项</span>
      </div>
    </div>
  </XdFigure>
</template>
