<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

// 容量 8 的缓冲：序号 3 刚被淘汰，序号 11 刚写入
const kept = [4, 5, 6, 7, 8, 9, 10, 11];
</script>

<template>
  <XdFigure caption="内存实现以递增序号作续页令牌：满了淘汰最旧的，序号不回退，已发出的令牌仍指向正确的位置" :min-width="700">
    <div class="xd-col is-center">
      <div class="xd-row">
        <div class="xd-box is-muted cell">
          <span class="xd-title">3</span>
          <span class="xd-sub">已淘汰</span>
        </div>
        <span class="xd-arrow is-left" />
        <div class="xd-group">
          <span class="xd-group-label">保留最近 Capacity 条（此例为 8）</span>
          <div class="xd-row">
            <div v-for="seq in kept" :key="seq" class="xd-box cell" :class="{ 'is-brand': seq === 11 }">
              <span class="xd-title">{{ seq }}</span>
              <span class="xd-sub">{{ seq === 11 ? "新写入" : "事件" }}</span>
            </div>
          </div>
        </div>
      </div>
      <div class="xd-row">
        <div class="xd-box is-left">
          <span class="xd-title">第一页：PageSize = 4</span>
          <span class="xd-sub">返回 4、5、6、7，令牌 <code>"7"</code></span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box is-left">
          <span class="xd-title">带令牌 "7" 再查</span>
          <span class="xd-sub">从序号大于 7 的开始：8、9、10、11，令牌为 <code>null</code></span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.cell {
  min-width: 52px;
  padding: 6px 4px;
}
</style>
