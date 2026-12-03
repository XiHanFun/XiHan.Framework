<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="远程 Provider 把字节存储的每个方法映射成一个代理操作，按操作 ID 直接执行、不经管道；插件用任意语言实现 cache-entries.* 并管理自己的后端" :min-width="900">
    <div class="xd-row is-top">
      <div class="xd-group">
        <span class="xd-group-label">宿主进程</span>
        <div class="xd-row">
          <div class="xd-col">
            <div class="xd-box is-left"><span class="xd-title">ISharedCache</span><span class="xd-sub">SerializingCache</span></div>
            <div class="xd-box is-left"><span class="xd-title">IDistributedLock</span></div>
            <div class="xd-box is-left"><span class="xd-title">IDistributedCache</span></div>
            <div class="xd-box is-left"><span class="xd-title">IdempotencyMiddleware</span></div>
          </div>
          <span class="xd-arrow" />
          <div class="xd-col">
            <div class="xd-box is-brand">
              <span class="xd-title">RemoteCacheStore</span>
              <span class="xd-sub">核对 CacheKey 与过期选项</span>
              <span class="xd-sub">键严格编成 UTF-8，值编成 base64</span>
              <span class="xd-sub">每次带 TimeoutMilliseconds 截止时间</span>
            </div>
            <span class="xd-arrow is-down" />
            <div class="xd-box">
              <span class="xd-title">IOperationInvoker.ExecuteAsync</span>
              <span class="xd-sub">不经管道：避免幂等中间件递归</span>
            </div>
            <span class="xd-arrow is-down" />
            <div class="xd-box">
              <span class="xd-title">代理操作 cache-entries.*</span>
              <span class="xd-sub">Plugins.OutOfProcess 按目录发现并登记</span>
            </div>
          </div>
        </div>
      </div>
      <div class="xd-col is-center bridge">
        <span class="xd-arrow-label">xihan.plugin.v1<span class="xd-arrow is-long" /></span>
      </div>
      <div class="xd-group">
        <span class="xd-group-label">插件进程（任意语言）</span>
        <div class="xd-col">
          <div class="xd-box">
            <span class="xd-title">操作处理器</span>
            <span class="xd-sub">get · set · try-add · remove · try-remove</span>
            <span class="xd-sub">try-refresh · get-many · set-many · remove-many</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box">
            <span class="xd-title">插件自己的后端</span>
            <span class="xd-sub">如 Go SDK 的 caching.Store / MemoryStore</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.bridge {
  align-self: center;
}
</style>
