<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="ip2region 数据文件有两种记录格式：第五段是两位大写字母的按带国家代码的格式拆，否则按带区域段的格式拆；0 与空段视为未知" :min-width="800">
    <table class="xd-table">
      <thead>
        <tr>
          <th>记录格式</th>
          <th>第 1 段</th>
          <th>第 2 段</th>
          <th>第 3 段</th>
          <th>第 4 段</th>
          <th>第 5 段</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>带国家代码<br /><code>中国|广东省|深圳市|电信|CN</code></td>
          <td><code>Country</code></td>
          <td><code>Province</code></td>
          <td><code>City</code></td>
          <td><code>Isp</code></td>
          <td><span class="xd-good"><code>CountryCode</code></span></td>
        </tr>
        <tr>
          <td>带区域段<br /><code>中国|0|广东省|深圳市|电信</code></td>
          <td><code>Country</code></td>
          <td><span class="xd-mid">区域，丢弃</span></td>
          <td><code>Province</code></td>
          <td><code>City</code></td>
          <td><code>Isp</code>；<span class="xd-bad">CountryCode 为 null</span></td>
        </tr>
        <tr>
          <td>第 1 段是 <code>Reserved</code>，或四个字段全部未知</td>
          <td colspan="5"><span class="xd-bad">无值</span></td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
