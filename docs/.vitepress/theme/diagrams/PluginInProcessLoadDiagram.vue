<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const shared = ["XiHan.Framework.*", "Microsoft.Extensions.*", "System.*", "netstandard", "mscorlib"];
</script>

<template>
  <XdFigure caption="进程内插件在自己的可收集加载上下文里运行：框架与基础库跟宿主共享同一份类型，私有依赖按插件的 .deps.json 单独解析，服务进插件自己的容器" :min-width="780">
    <div class="xd-group">
      <span class="xd-group-label">宿主进程</span>
      <div class="xd-row is-top">
        <div class="xd-box is-left">
          <span class="xd-title">默认加载上下文</span>
          <span class="xd-sub">宿主应用与这些前缀的程序集：</span>
          <div>
            <span v-for="name in shared" :key="name" class="xd-tag">{{ name }}</span>
          </div>
          <span class="xd-sub">宿主配置（插件拿到只读视图）</span>
        </div>
        <span class="xd-arrow-label">共享类型<span class="xd-arrow is-long is-left" /></span>
        <div class="xd-group is-brand">
          <span class="xd-group-label">PluginLoadContext（可收集）</span>
          <div class="xd-col">
            <div class="xd-box is-brand">
              <span class="xd-title">&lt;package&gt;.dll</span>
              <span class="xd-sub">入口类型 <code>entry</code> 实现 <code>IPlugin</code></span>
            </div>
            <div class="xd-row">
              <div class="xd-box xd-fill">
                <span class="xd-title">私有依赖</span>
                <span class="xd-sub">按 .deps.json 解析</span>
              </div>
              <div class="xd-box xd-fill">
                <span class="xd-title">原生库</span>
                <span class="xd-sub">AssemblyDependencyResolver</span>
              </div>
            </div>
            <div class="xd-box">
              <span class="xd-title">插件专属容器</span>
              <span class="xd-sub">Configure 里注册 → StartAsync 里解析</span>
            </div>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
