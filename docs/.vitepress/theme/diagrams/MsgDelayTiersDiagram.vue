<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const tiers = ["1 秒", "5 秒", "10 秒", "30 秒", "1 分", "5 分", "10 分", "30 分", "1 时", "2 时", "6 时", "12 时", "1 天"];
const used = new Set(["5 秒", "30 秒", "1 分"]);

const hops = [
  { tier: "1 分钟档", left: "剩余 95 秒" },
  { tier: "30 秒档", left: "剩余 35 秒" },
  { tier: "5 秒档", left: "剩余 5 秒" },
];
</script>

<template>
  <XdFigure caption="剩余延迟每次进不超过它的最大档位，出来按新的剩余延迟再分档：95 秒经 1 分钟、30 秒、5 秒三档后投递" :min-width="800">
    <div class="xd-col is-center">
      <div class="xd-row">
        <span class="xd-note">缺省档位</span>
        <span v-for="tier in tiers" :key="tier" class="xd-tag" :class="{ 'is-brand': used.has(tier) }">{{ tier }}</span>
      </div>
      <div class="xd-row">
        <div class="xd-box">
          <span class="xd-title">排期</span>
          <span class="xd-sub">NotBefore = 现在 + 95 秒</span>
        </div>
        <template v-for="hop in hops" :key="hop.tier">
          <span class="xd-arrow-label">{{ hop.left }}<span class="xd-arrow" /></span>
          <div class="xd-box is-brand">
            <span class="xd-title">{{ hop.tier }}</span>
            <span class="xd-sub">停留后回到路由</span>
          </div>
        </template>
        <span class="xd-arrow-label">剩余不大于 0<span class="xd-arrow" /></span>
        <div class="xd-box">
          <span class="xd-title">目标主题</span>
          <span class="xd-sub">照常投递</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
