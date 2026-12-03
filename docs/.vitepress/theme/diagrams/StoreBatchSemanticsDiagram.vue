<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const items = [
  { key: "2026/10/inv-1.pdf", result: "成功：BlobMetadata", tone: "good" },
  { key: "2026/10/inv-2.pdf", result: "失败：OBJECTSTORAGE_CONFLICT_001", tone: "bad" },
  { key: "2026/10/inv-3.pdf", result: "成功：BlobMetadata", tone: "good" },
];
</script>

<template>
  <XdFigure caption="批量写入按顺序逐项执行，逐项结果与入参等长同序；一项失败不影响其余项，已完成的项不回滚" :min-width="720">
    <div class="xd-row is-top">
      <div class="xd-group">
        <span class="xd-group-label">入参 uploads</span>
        <div class="xd-col">
          <div v-for="(item, index) in items" :key="item.key" class="xd-box is-left">
            <span class="xd-sub">[{{ index }}]</span>
            <code>{{ item.key }}</code>
          </div>
        </div>
      </div>
      <div class="xd-col is-center middle">
        <span class="xd-arrow-label">逐项执行<span class="xd-arrow is-long" /></span>
        <span class="xd-note">每两项之间检查取消</span>
      </div>
      <div class="xd-group">
        <span class="xd-group-label">返回 IReadOnlyList&lt;Result&lt;BlobMetadata&gt;&gt;</span>
        <div class="xd-col">
          <div v-for="(item, index) in items" :key="item.key" class="xd-box is-left" :class="{ 'is-brand': item.tone === 'good' }">
            <span class="xd-sub">[{{ index }}]</span>
            <span :class="item.tone === 'good' ? 'xd-good' : 'xd-bad'">{{ item.result }}</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.middle {
  align-self: center;
}
</style>
