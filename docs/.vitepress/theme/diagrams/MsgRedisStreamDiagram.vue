<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="每个主题一条流，竞争组的实例分摊条目、确认才移出待确认列表，空闲太久的由别的实例回收；延迟集合到期搬进流，用完次数的进死信流" :min-width="860">
    <div class="xd-col">
      <div class="xd-row is-top">
        <div class="xd-col is-center mid">
          <div class="xd-box">
            <span class="xd-title">发布方</span>
            <span class="xd-sub">XADD NOMKSTREAM</span>
            <span class="xd-sub">MAXLEN ~ MaxLength</span>
          </div>
          <div class="xd-box is-muted">
            <span class="xd-title">延迟集合</span>
            <span class="xd-sub">{前缀主题}:delayed</span>
            <span class="xd-sub">到期由 Lua 搬进流</span>
          </div>
        </div>
        <span class="xd-arrow mid" />
        <div class="xd-box is-brand mid">
          <span class="xd-title">流 xihan:messaging:orders</span>
          <span class="xd-sub">字段 envelope</span>
          <span class="xd-sub">全部组确认过的由 XTRIM MINID 裁掉</span>
        </div>
        <span class="xd-arrow mid" />
        <div class="xd-col">
          <div class="xd-group is-brand">
            <span class="xd-group-label">消费组 xihan（竞争）</span>
            <div class="xd-row">
              <div class="xd-box">
                <span class="xd-title">实例 A 的消费者</span>
                <span class="xd-sub">XREADGROUP · XACK</span>
              </div>
              <div class="xd-box">
                <span class="xd-title">实例 B 的消费者</span>
                <span class="xd-sub">XAUTOCLAIM 回收空闲条目</span>
              </div>
            </div>
            <span class="xd-note">待确认列表记投递次数，即尝试号</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">广播组 xihan@&lt;实例标识&gt;</span>
            <span class="xd-sub">每个实例一个，停止时删除</span>
          </div>
        </div>
      </div>
      <div class="xd-row">
        <span class="xd-note">竞争订阅用完次数：</span>
        <span class="xd-tag">死信流 xihan:messaging:orders.dlq（字段 envelope、attempt、error）</span>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.mid {
  align-self: center;
}
</style>
