<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="每个 Wasm 插件一个沙箱实例：资源上限由宿主配置，对外只有宿主映射的目录与三个受权限约束的导入，越界即陷阱并按崩溃重建" :min-width="820">
    <div class="xd-row is-top">
      <div class="xd-group is-brand">
        <span class="xd-group-label">沙箱实例（每插件一个，调用串行）</span>
        <div class="xd-grid" style="--xd-cols: 2">
          <div class="xd-box is-left">
            <span class="xd-title">线性内存</span>
            <span class="xd-sub"><code>MemoryLimitBytes</code>，缺省 64 MiB</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">表</span>
            <span class="xd-sub"><code>MaxTableElements</code>，缺省 100000</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">栈</span>
            <span class="xd-sub"><code>StackLimitBytes</code>，缺省 1 MiB</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">CPU</span>
            <span class="xd-sub">epoch 中断，每 <code>EpochIntervalMilliseconds</code> 走一格</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">截止时间</span>
            <span class="xd-sub">操作：调用的剩余时间或 <code>CallTimeoutSeconds</code></span>
            <span class="xd-sub">中间件：<code>MiddlewareTimeoutMilliseconds</code></span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">WASI preview 1</span>
            <span class="xd-sub">无网络 · stdout/stderr 丢弃</span>
            <span class="xd-sub">只有四个 <code>XIHAN_PLUGIN_*</code> 环境变量</span>
          </div>
        </div>
      </div>
      <div class="xd-col">
        <div class="xd-box is-left">
          <span class="xd-title">预开放目录</span>
          <span class="xd-sub"><code>Mounts:&lt;清单 ID&gt;:&lt;客体路径&gt;</code></span>
          <span class="xd-sub">对应清单的 <code>fs.read:</code> / <code>fs.write:</code></span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title"><code>xihan.log</code></span>
          <span class="xd-sub">不需要权限，单条只读前 16 KiB</span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title"><code>xihan.invoke</code></span>
          <span class="xd-sub"><code>capability:kernel.pipeline</code></span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title"><code>xihan.publish</code></span>
          <span class="xd-sub"><code>capability:messaging.queue</code></span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
