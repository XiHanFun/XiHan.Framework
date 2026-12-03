<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const steps = [
  { title: "回环或私有网段？", sub: "IPv4 的 10/8、172.16/12、192.168/16；IPv6 的链路本地、站点本地、组播", branch: "是", outcome: "无值，不查库" },
  { title: "该地址族的 xdb 可用？", sub: "首次用到时整库读进内存；文件缺失或加载失败记一条警告", branch: "否", outcome: "无值（该族一律）" },
  { title: "在内存里查询", sub: "单次查询抛错只记 Debug 日志，地址不进日志", branch: "抛错", outcome: "无值" },
  { title: "解析记录文本", sub: "按两种记录格式拆段，0 与空段视为未知", branch: "Reserved / 全部未知", outcome: "无值" },
];
</script>

<template>
  <XdFigure caption="Ip2RegionResolver.Resolve 的判定顺序：任何一步取不到都返回无值而不抛出，调用方只需处理有值与无值两种情况" :min-width="840">
    <div class="xd-col is-center">
      <div class="xd-box is-muted step">
        <span class="xd-title">Resolve(IPAddress)</span>
        <span class="xd-sub">IPv4 映射的 IPv6 地址先还原为 IPv4</span>
      </div>
      <span class="xd-arrow is-down" />
      <template v-for="(step, index) in steps" :key="step.title">
        <div class="xd-row">
          <div class="xd-box step" :class="{ 'is-brand': index === 1 }">
            <span class="xd-title">{{ step.title }}</span>
            <span class="xd-sub">{{ step.sub }}</span>
          </div>
          <span class="xd-arrow-label">{{ step.branch }}<span class="xd-arrow is-long" /></span>
          <div class="xd-box is-muted outcome">{{ step.outcome }}</div>
        </div>
        <span class="xd-arrow is-down" />
      </template>
      <div class="xd-box is-brand">
        <span class="xd-title">IpRegion</span>
        <span class="xd-sub">Country · Province · City · Isp · CountryCode，各段可缺</span>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.step {
  width: 440px;
}

.outcome {
  width: 170px;
  font-size: 12px;
}
</style>
