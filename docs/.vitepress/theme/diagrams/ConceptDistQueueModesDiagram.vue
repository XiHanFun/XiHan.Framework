<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="队列里一条消息只给一个消费者，广播让每个实例各收一份，流把消息按分区记成日志、消费组各自记位点并能回到过去重读" :min-width="860">
    <div class="xd-row is-top">
      <div class="xd-group xd-fill">
        <span class="xd-group-label">队列 · 竞争消费</span>
        <div class="xd-col is-center">
          <div class="xd-box">
            <span class="xd-title">生产者</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-brand">
            <span class="xd-title">队列</span>
            <span class="xd-sub">m1 · m2 · m3，消费即出队</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-row">
            <div class="xd-box">
              <span class="xd-title">实例 A</span>
              <span class="xd-sub">m1 · m3</span>
            </div>
            <div class="xd-box">
              <span class="xd-title">实例 B</span>
              <span class="xd-sub">m2</span>
            </div>
          </div>
          <span class="xd-note">分摊负载，失败重试、进死信</span>
        </div>
      </div>
      <div class="xd-group xd-fill">
        <span class="xd-group-label">广播</span>
        <div class="xd-col is-center">
          <div class="xd-box">
            <span class="xd-title">生产者</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-brand">
            <span class="xd-title">主题</span>
            <span class="xd-sub">每个在线实例一个订阅</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-row">
            <div class="xd-box">
              <span class="xd-title">实例 A</span>
              <span class="xd-sub">m1 · m2 · m3</span>
            </div>
            <div class="xd-box">
              <span class="xd-title">实例 B</span>
              <span class="xd-sub">m1 · m2 · m3</span>
            </div>
          </div>
          <span class="xd-note">尽力而为，离线期间的收不到</span>
        </div>
      </div>
      <div class="xd-group xd-fill">
        <span class="xd-group-label">流 · 分区日志</span>
        <div class="xd-col is-center">
          <div class="xd-box">
            <span class="xd-title">生产者</span>
            <span class="xd-sub">按分区键选分区</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-brand">
            <span class="xd-title">分区 0：k1₁ · k1₂ · k3₁</span>
            <span class="xd-sub">分区 1：k2₁ · k2₂</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-row">
            <div class="xd-box">
              <span class="xd-title">消费组 X</span>
              <span class="xd-sub">位点 0:2 · 1:1</span>
            </div>
            <div class="xd-box">
              <span class="xd-title">消费组 Y</span>
              <span class="xd-sub">位点 0:0 · 1:0</span>
            </div>
          </div>
          <span class="xd-note">同键有序，保留期内可重放</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
