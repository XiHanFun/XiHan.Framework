<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="旁路缓存：读时未命中才回源并写回，写时先改数据库再删缓存，让下一次读取重新加载" :min-width="760">
    <div class="xd-row is-top">
      <div class="xd-group xd-fill">
        <span class="xd-group-label">读</span>
        <div class="xd-col">
          <div class="xd-row">
            <div class="xd-box">
              <span class="xd-title">应用</span>
              <span class="xd-sub"><code>GetOrCreateAsync</code></span>
            </div>
            <span class="xd-arrow" />
            <div class="xd-box is-brand">
              <span class="xd-title">缓存</span>
              <span class="xd-sub">命中：直接返回</span>
            </div>
          </div>
          <div class="xd-arrow-label">
            <span class="xd-arrow is-down" />
            <span>未命中，同键只回源一次</span>
          </div>
          <div class="xd-row">
            <div class="xd-box">
              <span class="xd-title">数据库</span>
              <span class="xd-sub">执行工厂，查出结果</span>
            </div>
            <span class="xd-arrow" />
            <div class="xd-box is-brand">
              <span class="xd-title">写回缓存</span>
              <span class="xd-sub">带过期时间</span>
            </div>
          </div>
        </div>
      </div>
      <div class="xd-group xd-fill">
        <span class="xd-group-label">写</span>
        <div class="xd-col">
          <div class="xd-row">
            <div class="xd-box">
              <span class="xd-title">应用</span>
              <span class="xd-sub">修改数据</span>
            </div>
            <span class="xd-arrow" />
            <div class="xd-box">
              <span class="xd-title">数据库</span>
              <span class="xd-sub">提交</span>
            </div>
          </div>
          <div class="xd-arrow-label">
            <span class="xd-arrow is-down" />
            <span>提交成功之后</span>
          </div>
          <div class="xd-row">
            <div class="xd-box is-brand">
              <span class="xd-title">删除缓存</span>
              <span class="xd-sub"><code>RemoveAsync</code> 或换代数</span>
            </div>
            <span class="xd-arrow" />
            <div class="xd-box is-muted">
              <span class="xd-title">下一次读取</span>
              <span class="xd-sub">未命中，加载新值</span>
            </div>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
