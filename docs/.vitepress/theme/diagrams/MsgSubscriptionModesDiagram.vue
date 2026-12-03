<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const instances = ["实例 A", "实例 B", "实例 C"];
</script>

<template>
  <XdFigure caption="竞争订阅的一条消息只交给订阅了主题的一个实例，广播订阅交给每个在线实例各一份" :min-width="760">
    <div class="xd-row is-top">
      <div class="xd-group xd-fill">
        <span class="xd-group-label">Competing（缺省）</span>
        <div class="xd-col is-center">
          <div class="xd-box">
            <span class="xd-title">主题 orders</span>
            <span class="xd-sub">一条消息</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-row">
            <div v-for="(name, index) in instances" :key="name" class="xd-box" :class="index === 0 ? 'is-brand' : 'is-muted'">
              <span class="xd-title">{{ name }}</span>
              <span class="xd-sub">{{ index === 0 ? "执行处理器" : "不收到" }}</span>
            </div>
          </div>
          <span class="xd-note">失败到上限进死信</span>
        </div>
      </div>
      <div class="xd-group xd-fill">
        <span class="xd-group-label">Broadcast</span>
        <div class="xd-col is-center">
          <div class="xd-box">
            <span class="xd-title">主题 sessions.revoked</span>
            <span class="xd-sub">一条消息</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-row">
            <div v-for="name in instances" :key="name" class="xd-box is-brand">
              <span class="xd-title">{{ name }}</span>
              <span class="xd-sub">执行处理器</span>
            </div>
          </div>
          <span class="xd-note">只有在线的实例收到；失败到上限丢弃，不进死信</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
