<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { x: 120, title: "实例 A", sub: "持有者" },
  { x: 380, title: "ICacheStore", sub: "键 lock:<资源>" },
  { x: 640, title: "实例 B", sub: "带 WaitTime 等待" },
];
</script>

<template>
  <XdFigure caption="租约锁的一生：不存在才写取得锁，按令牌比较后重设到期续约，按令牌比较删释放；等待方隔 RetryInterval 重试，到截止时刻为止" :min-width="780">
    <svg class="xd-svg" width="760" height="520" viewBox="0 0 760 520" role="img" aria-label="分布式锁获取、续约、释放与等待的时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <g v-for="lane in lanes" :key="lane.title">
        <rect class="xd-s-box" :x="lane.x - 90" y="8" width="180" height="44" rx="6" />
        <text class="xd-s-title" :x="lane.x" y="27" text-anchor="middle">{{ lane.title }}</text>
        <text class="xd-s-sub" :x="lane.x" y="44" text-anchor="middle">{{ lane.sub }}</text>
        <line class="xd-s-line is-dash" :x1="lane.x" y1="52" :x2="lane.x" y2="510" />
      </g>

      <line class="xd-s-line is-brand" x1="120" y1="90" x2="376" y2="90" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="250" y="84" text-anchor="middle">TryAddAsync(令牌 a, ttl)</text>
      <line class="xd-s-line is-dash" x1="380" y1="114" x2="124" y2="114" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="250" y="108" text-anchor="middle">true → LockHandle</text>
      <text class="xd-s-sub" x="250" y="132" text-anchor="middle">ExpiresAt = 发请求前的时刻 + ttl</text>

      <line class="xd-s-line" x1="640" y1="164" x2="384" y2="164" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="510" y="158" text-anchor="middle">TryAddAsync(令牌 b, ttl)</text>
      <line class="xd-s-line is-dash" x1="380" y1="188" x2="636" y2="188" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="510" y="182" text-anchor="middle">false：被占用</text>
      <text class="xd-s-sub" x="510" y="206" text-anchor="middle">隔 RetryInterval 再试，不排队</text>

      <line class="xd-s-line" x1="120" y1="242" x2="376" y2="242" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="250" y="236" text-anchor="middle">TryRefreshAsync(令牌 a, ttl)</text>
      <line class="xd-s-line is-dash" x1="380" y1="266" x2="124" y2="266" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="250" y="260" text-anchor="middle">true：到期时刻重设</text>
      <text class="xd-s-sub" x="250" y="284" text-anchor="middle">每隔 RenewInterval 自动续期，ExpiresAt 后移</text>

      <line class="xd-s-line" x1="640" y1="318" x2="384" y2="318" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="510" y="312" text-anchor="middle">重试仍为 false</text>

      <line class="xd-s-line is-brand" x1="120" y1="360" x2="376" y2="360" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="250" y="354" text-anchor="middle">TryRemoveAsync(令牌 a)</text>
      <text class="xd-s-sub" x="250" y="378" text-anchor="middle">释放：先停续期，再按令牌比较删</text>

      <line class="xd-s-line is-brand" x1="640" y1="410" x2="384" y2="410" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="510" y="404" text-anchor="middle">TryAddAsync(令牌 b, ttl)</text>
      <line class="xd-s-line is-dash" x1="380" y1="434" x2="636" y2="434" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="510" y="428" text-anchor="middle">true：B 取得锁</text>

      <text class="xd-s-accent" x="380" y="476" text-anchor="middle">续约返回 false、存储抛出、或到 ExpiresAt 还没续上：句柄失锁，Lost 被取消</text>
      <text class="xd-s-sub" x="380" y="498" text-anchor="middle">截止时仍被占用：TryAcquireAsync 无值；AcquireAsync 返回 CACHING_CONFLICT_004（WaitTime 为 0 时是 001）</text>
    </svg>
  </XdFigure>
</template>
