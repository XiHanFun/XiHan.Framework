<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const runners = [
  { title: "Caching.InMemory 的测试", sub: "role: default", brand: true },
  { title: "Caching.Redis 的测试", sub: "XIHAN_TEST_REDIS", brand: false },
  { title: "Caching.Remote 的测试", sub: "适配器 + Go 插件", brand: false },
  { title: "你的 Provider 的测试", sub: "继承同一个基类", brand: false },
];
</script>

<template>
  <XdFigure caption="套件把契约语义写成一组抽象用例；默认实现与每个 Provider 各写一个派生类、只给出被测对象，跑的是同一批用例" :min-width="820">
    <div class="xd-col is-center">
      <div class="xd-group is-brand suite">
        <span class="xd-group-label">XiHan.Framework.Caching.Conformance</span>
        <div class="xd-row">
          <div class="xd-box is-brand">
            <span class="xd-title">abstract class CacheStoreConformance</span>
            <span class="xd-sub">[Fact] 读写往返 · 键区分大小写 · 批量保持顺序 · 不存在才写只有一个赢家 · 滑动过期 · 分布式锁 …</span>
          </div>
          <div class="xd-col">
            <span class="xd-tag">abstract CreateStore()</span>
            <span class="xd-tag">virtual ExpirationGrace</span>
            <span class="xd-tag">virtual SupportsRefresh</span>
            <span class="xd-tag">virtual KeyPrefixBytes</span>
          </div>
        </div>
      </div>
      <span class="xd-arrow is-down" />
      <span class="xd-note">sealed class … : CacheStoreConformance，覆写 CreateStore()</span>
      <div class="xd-row">
        <div v-for="runner in runners" :key="runner.title" class="xd-box" :class="{ 'is-brand': runner.brand }">
          <span class="xd-title">{{ runner.title }}</span>
          <span class="xd-sub">{{ runner.sub }}</span>
        </div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-box is-muted">
        <span class="xd-title">同一批用例全部通过</span>
        <span class="xd-sub">换 Provider 只改包引用与配置，行为不变</span>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.suite {
  width: 100%;
}
</style>
