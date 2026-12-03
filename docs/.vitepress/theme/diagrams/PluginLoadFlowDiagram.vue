<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const checks = ["读清单", "核对种类与隔离级别", "核对权限与 config / binding 授予", "入口文件存在"];
const starts = ["启动进程或实例化模块", "握手：声明与清单一致"];
const registers = ["代理操作 + 权限码", "消息目录", "事件订阅", "中间件（只有 Wasm）"];
</script>

<template>
  <XdFigure caption="进程外与 Wasm 插件从目录到可调用的路径：插件代码运行之前先过清单与权限，握手核对之后才登记它贡献的东西" :min-width="820">
    <div class="xd-col is-center">
      <div class="xd-row">
        <div class="xd-box is-muted">
          <span class="xd-title">插件目录</span>
          <span class="xd-sub">配置 Directories 或 LoadAsync(PluginSource)</span>
        </div>
        <span class="xd-arrow" />
        <template v-for="(step, index) in checks" :key="step">
          <div class="xd-box">{{ step }}</div>
          <span v-if="index < checks.length - 1" class="xd-arrow" />
        </template>
      </div>
      <span class="xd-arrow-label">不合格：以 Failed 登记，不运行插件代码<span class="xd-arrow is-down" /></span>
      <div class="xd-row">
        <template v-for="(step, index) in starts" :key="step">
          <div class="xd-box">{{ step }}</div>
          <span v-if="index < starts.length - 1" class="xd-arrow" />
        </template>
        <span class="xd-arrow" />
        <div class="xd-group is-brand">
          <span class="xd-group-label">以清单 ID 为归属登记，卸载时按归属撤回</span>
          <div class="xd-row">
            <div v-for="item in registers" :key="item" class="xd-box is-brand">{{ item }}</div>
          </div>
        </div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-row">
        <div class="xd-box">
          <span class="xd-title">onStartup：Configure（配置节与绑定）→ Start → 健康监视</span>
          <span class="xd-sub">失败进入 Failed，后台按退避重试</span>
        </div>
        <div class="xd-box is-muted">
          <span class="xd-title">只写 onOperation / onEvent：懒激活</span>
          <span class="xd-sub">握手后停下，首次调用或投递时再启动</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
