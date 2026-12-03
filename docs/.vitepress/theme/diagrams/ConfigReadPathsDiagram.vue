<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="同一棵配置树两条读取路径：框架选项在装配时读成单例，应用选项经 IOptionsMonitor 跟随重载" :min-width="760">
    <div class="xd-row">
      <div class="xd-box is-brand">
        <span class="xd-title"><code>IConfiguration</code></span>
        <span class="xd-sub">文件 · 环境变量 · 命令行</span>
        <span class="xd-sub">挂载目录 · 远程配置 · 密钥</span>
      </div>
      <span class="xd-arrow" />
      <div class="xd-col">
        <div class="xd-group">
          <span class="xd-group-label">框架选项 XiHan:*</span>
          <div class="xd-row">
            <div class="xd-box">
              <span class="xd-title"><code>AddXiHan</code></span>
              <span class="xd-sub">装配时执行一次</span>
            </div>
            <span class="xd-arrow" />
            <div class="xd-box">
              <span class="xd-title"><code>FromConfiguration</code></span>
              <span class="xd-sub">逐键读取、校验</span>
            </div>
            <span class="xd-arrow" />
            <div class="xd-box">
              <span class="xd-title">单例选项</span>
              <span class="xd-sub">特性与中间件使用</span>
            </div>
            <span class="xd-tag">改了要重启</span>
          </div>
        </div>
        <div class="xd-group is-brand">
          <span class="xd-group-label">应用选项</span>
          <div class="xd-row">
            <div class="xd-box">
              <span class="xd-title"><code>Configure&lt;T&gt;</code></span>
              <span class="xd-sub">绑定一个配置节</span>
            </div>
            <span class="xd-arrow is-brand" />
            <div class="xd-box">
              <span class="xd-title"><code>IOptionsMonitor&lt;T&gt;</code></span>
              <span class="xd-sub">监听重载令牌</span>
            </div>
            <span class="xd-arrow is-brand" />
            <div class="xd-box is-brand">
              <span class="xd-title"><code>CurrentValue</code></span>
              <span class="xd-sub"><code>OnChange</code> 回调</span>
            </div>
            <span class="xd-tag is-brand">配置源重载即更新</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
