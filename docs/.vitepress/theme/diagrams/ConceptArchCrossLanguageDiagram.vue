<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="别的语言写的插件进程经 xihan.plugin.v1 接进 .NET 宿主，它声明的操作成为代理操作，和本地操作一样经完整管道、按各协议发布" :min-width="880">
    <div class="xd-row is-top">
      <div class="xd-group callers">
        <span class="xd-group-label">调用方</span>
        <div class="xd-col">
          <span class="xd-tag">HTTP</span>
          <span class="xd-tag">gRPC</span>
          <span class="xd-tag">MCP</span>
          <span class="xd-tag">命令行</span>
        </div>
      </div>

      <span class="xd-arrow middle" />

      <div class="xd-group is-brand host">
        <span class="xd-group-label">.NET 宿主进程</span>
        <div class="xd-col">
          <div class="xd-box">
            <span class="xd-title">协议适配器</span>
            <span class="xd-sub">路由、方法名、tool 名都由操作 ID 推导</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-brand">
            <span class="xd-title">内核管道</span>
            <span class="xd-sub">认证、租户、授权、校验、幂等照常生效</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box">
            <span class="xd-title">代理操作</span>
            <span class="xd-sub">Plugins.OutOfProcess 按握手声明登记</span>
          </div>
        </div>
      </div>

      <div class="xd-col middle wire">
        <span class="xd-note">Invoke · HandleEvent</span>
        <span class="xd-arrow is-long is-brand" />
        <span class="xd-arrow is-long is-left" />
        <span class="xd-note">Host.Invoke · Host.Publish</span>
        <span class="xd-note">本机 gRPC，载荷是 JSON</span>
      </div>

      <div class="xd-group plugin">
        <span class="xd-group-label">插件进程</span>
        <div class="xd-col">
          <div class="xd-box">
            <span class="xd-title">SDK 的插件运行时</span>
            <span class="xd-sub">握手、生命周期、健康、回调客户端</span>
          </div>
          <div class="xd-box is-muted">
            <span class="xd-title">你的处理器</span>
            <span class="xd-sub">Go、TypeScript、Rust、Java、Python 或 PHP</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.callers {
  width: 110px;
}

.host {
  width: 300px;
}

.plugin {
  width: 230px;
}

.middle {
  align-self: center;
}

.wire {
  align-items: center;
}
</style>
