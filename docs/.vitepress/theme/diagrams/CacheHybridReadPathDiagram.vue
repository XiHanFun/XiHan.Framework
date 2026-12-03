<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="两级缓存的读写路径：读先查 L1，未命中读 L2 并在失效轮次没变时回填；写与删先 L2 后 L1" :min-width="820">
    <div class="xd-col">
      <div class="xd-row">
        <div class="xd-box is-brand">
          <span class="xd-title">GetAsync&lt;T&gt;(k)</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box">
          <span class="xd-title">L1 命中？</span>
          <span class="xd-sub">有界 LRU · 对象引用</span>
        </div>
        <span class="xd-arrow-label">是<span class="xd-arrow" /></span>
        <div class="xd-box">
          <span class="xd-title">直接返回</span>
          <span class="xd-sub">不出进程，不延长 L2 的滑动过期</span>
        </div>
      </div>
      <div class="xd-row">
        <span class="xd-arrow-label">否<span class="xd-arrow is-down" /></span>
      </div>
      <div class="xd-row">
        <div class="xd-box">
          <span class="xd-title">记下 k 所在条带的失效轮次</span>
          <span class="xd-sub">64 个条带，按键的散列分</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box">
          <span class="xd-title">读 L2</span>
          <span class="xd-sub">ISharedCache.GetAsync</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box">
          <span class="xd-title">轮次没变？</span>
        </div>
        <span class="xd-arrow-label">是<span class="xd-arrow" /></span>
        <div class="xd-box is-brand">
          <span class="xd-title">回填 L1</span>
          <span class="xd-sub">存活 LocalTimeToLive</span>
        </div>
      </div>
      <div class="xd-row">
        <span class="xd-note">轮次变了（读的途中这个键被写、被删或收到变更通知）：照常返回读到的值，但不回填，下一次再读 L2</span>
      </div>
      <div class="xd-row">
        <div class="xd-group xd-fill">
          <span class="xd-group-label">写与删</span>
          <div class="xd-row">
            <div class="xd-box"><span class="xd-title">SetAsync · RemoveAsync</span></div>
            <span class="xd-arrow" />
            <div class="xd-box is-brand">
              <span class="xd-title">先 L2</span>
              <span class="xd-sub">失败就抛出，L1 不动</span>
            </div>
            <span class="xd-arrow" />
            <div class="xd-box">
              <span class="xd-title">再 L1</span>
              <span class="xd-sub">L1 存活 = min(条目过期, LocalTimeToLive)</span>
            </div>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
