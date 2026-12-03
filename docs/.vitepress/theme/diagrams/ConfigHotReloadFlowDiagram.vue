<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="ConfigMap 改动传到应用的路径：轮询式文件监视发现变化，重载令牌通知 IOptionsMonitor；框架选项不在这条路径上" :min-width="720">
    <div class="xd-col">
      <div class="xd-row">
        <div class="xd-box">
          <span class="xd-title">ConfigMap 更新</span>
          <span class="xd-sub"><code>kubectl apply</code> / <code>kubectl edit</code></span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box">
          <span class="xd-title">kubelet 同步卷</span>
          <span class="xd-sub">切换 <code>..data</code> 符号链接，有同步延迟</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box is-brand">
          <span class="xd-title">轮询式文件监视</span>
          <span class="xd-sub"><code>DOTNET_USE_POLLING_FILE_WATCHER=1</code></span>
        </div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-row">
        <div class="xd-box">
          <span class="xd-title">JSON 配置源重载</span>
          <span class="xd-sub">每个文件一个源，<code>ReloadOnChange</code></span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box">
          <span class="xd-title"><code>IConfiguration</code> 重载令牌</span>
          <span class="xd-sub"><code>GetReloadToken()</code> 触发</span>
        </div>
        <span class="xd-arrow is-brand" />
        <div class="xd-box is-brand">
          <span class="xd-title"><code>IOptionsMonitor&lt;T&gt;</code></span>
          <span class="xd-sub"><code>CurrentValue</code> 换新值，<code>OnChange</code> 回调</span>
        </div>
      </div>
      <div class="xd-row">
        <div class="xd-box is-muted">
          <span class="xd-title">不跟随的部分</span>
          <span class="xd-sub"><code>XiHan:*</code> 框架选项与资源绑定（装配时已读）、<code>IOptions&lt;T&gt;</code>、运行中加进目录的文件、被环境变量覆盖的键</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
