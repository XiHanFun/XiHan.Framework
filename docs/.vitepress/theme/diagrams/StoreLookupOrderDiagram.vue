<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const rows = [
  { step: "1", locale: "zh-HK（请求的区域）", catalogs: "orders → samples → objectstorage …", hit: false },
  { step: "2", locale: "zh-CN、zh-TW（同语言的其他启用区域）", catalogs: "每个区域里按注册顺序问每个目录", hit: true },
  { step: "3", locale: "en-US（默认区域，DefaultLocale）", catalogs: "同上", hit: false },
  { step: "4", locale: "en-US（源语言）", catalogs: "同上；与默认区域相同时只查一次", hit: false },
];
</script>

<template>
  <XdFigure caption="外层沿回退链逐个区域找，内层按注册顺序问每个目录；调用方的语言有模板就不退到别的语言，全都没有时退回键与参数的描述" :min-width="740">
    <table class="xd-table">
      <thead>
        <tr>
          <th>次序</th>
          <th>区域</th>
          <th>目录</th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="row in rows" :key="row.step">
          <td>{{ row.step }}</td>
          <td><span :class="{ 'xd-good': row.hit }">{{ row.locale }}</span></td>
          <td>{{ row.catalogs }}</td>
        </tr>
        <tr>
          <td>兜底</td>
          <td colspan="2"><span class="xd-mid">MessageTemplate.Describe：键加按名排序的参数，不输出半截文案</span></td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
