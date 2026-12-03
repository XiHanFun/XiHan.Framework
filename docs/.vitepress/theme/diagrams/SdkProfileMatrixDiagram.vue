<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const impls = [".NET", "Go", "TypeScript", "Rust", "Java", "Python", "PHP"];

// 每行一个档：claims 与 impls 同序，true 为认领
const rows = [
  { profile: "core", note: "原语、清单、上下文、管道、模板、操作", claims: [true, true, true, true, true, true, true] },
  { profile: "plugin", note: "用本实现写进程外插件", claims: [false, true, true, true, true, true, true] },
  { profile: "host", note: "能力求解、插件宿主、协议映射、打包、迁移", claims: [true, false, false, false, false, false, false] },
  { profile: "wasm", note: "Wasm 插件 ABI（Experimental）", claims: [true, false, false, false, false, false, false] },
  { profile: "子系统档", note: "persistence、caching、messaging 等", claims: [true, false, false, false, false, false, false] },
  { profile: "provider:caching.distributed@1", note: "远程缓存 Provider 操作集", claims: [true, true, false, false, false, false, false] },
];
</script>

<template>
  <XdFigure caption="每个实现只对认领的档负责：.NET 承担宿主与全部子系统，六个 SDK 承担插件一侧" :min-width="760">
    <table class="xd-table">
      <thead>
        <tr>
          <th>一致性档</th>
          <th v-for="impl in impls" :key="impl">{{ impl }}</th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="row in rows" :key="row.profile">
          <td>
            <code>{{ row.profile }}</code>
            <div class="note">{{ row.note }}</div>
          </td>
          <td v-for="(claimed, index) in row.claims" :key="impls[index]" :class="claimed ? 'xd-good' : 'xd-bad'">
            {{ claimed ? "认领" : "—" }}
          </td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>

<style scoped>
.note {
  margin-top: 2px;
  font-size: 12px;
  color: var(--vp-c-text-2);
}
</style>
