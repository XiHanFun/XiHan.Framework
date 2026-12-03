<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const steps = [
  { title: "落在 AllowedNetworks 里？", sub: "唯一能放行元数据、链路本地与特殊用途段的配置", branch: "是", outcome: "放行", good: true },
  { title: "回环 127.0.0.0/8、::1？", sub: "本地开发才打开", branch: "是", outcome: "看 AllowLoopback", good: false },
  { title: "云的 IPv6 元数据地址？", sub: "AWS fd00:ec2::254、GCP fd20:ce::254、Oracle fd00:c1::a9fe:a9fe", branch: "是", outcome: "拒绝", good: false },
  { title: "私网 10/8、172.16/12、192.168/16、fc00::/7？", sub: "开私网不等于开元数据", branch: "是", outcome: "看 AllowPrivateNetwork", good: false },
  { title: "内嵌 IPv4 的 IPv6？", sub: "NAT64 64:ff9b::/96、6to4 2002::/16、IPv4 兼容 ::/96", branch: "是", outcome: "取出 IPv4，从头再判", good: false },
  { title: "IPv4 落在特殊用途段？", sub: "0/8、100.64/10、169.254/16、198.18/15、组播、保留、文档段等", branch: "是", outcome: "拒绝", good: false },
  { title: "IPv6 是全球单播 2000::/3？", sub: "其中 2001::/23、2001:db8::/32、3fff::/20 拒绝", branch: "否", outcome: "拒绝", good: false },
];
</script>

<template>
  <XdFigure caption="IsAllowed 的判定顺序：放行网段优先于一切拒绝规则，云元数据地址开了私网也拒绝，内嵌的 IPv4 按 IPv4 重判" :min-width="880">
    <div class="xd-col is-center">
      <div class="xd-box is-muted step">
        <span class="xd-title">IsAllowed(IPAddress)</span>
        <span class="xd-sub">IPv4 映射地址 ::ffff:0:0/96 先还原成 IPv4</span>
      </div>
      <span class="xd-arrow is-down" />
      <template v-for="step in steps" :key="step.title">
        <div class="xd-row">
          <div class="xd-box step">
            <span class="xd-title">{{ step.title }}</span>
            <span class="xd-sub">{{ step.sub }}</span>
          </div>
          <span class="xd-arrow-label">{{ step.branch }}<span class="xd-arrow is-long" /></span>
          <div class="xd-box outcome" :class="step.good ? 'is-brand' : 'is-muted'">{{ step.outcome }}</div>
        </div>
        <span class="xd-arrow is-down" />
      </template>
      <div class="xd-box is-brand">
        <span class="xd-title">放行</span>
        <span class="xd-sub">公网 IPv4 与全球单播 IPv6</span>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.step {
  width: 470px;
}

.outcome {
  width: 190px;
  font-size: 12px;
}
</style>
