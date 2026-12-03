<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="事件通知只说「发生了」，消费方回查发布方；事件携带状态把消费方要的数据一起带上，消费方存一份只读副本" :min-width="780">
    <div class="xd-col">
      <div class="xd-group">
        <span class="xd-group-label">事件通知</span>
        <div class="xd-row">
          <div class="xd-box">
            <span class="xd-title">订单服务</span>
            <span class="xd-sub">发布方</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box is-brand">
            <span class="xd-title"><code>orders.paid</code></span>
            <span class="xd-sub">只带 <code>orderId</code></span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box">
            <span class="xd-title">发货服务</span>
            <span class="xd-sub">消费方</span>
          </div>
          <div class="xd-arrow-label">
            <span>按标识回查</span>
            <span class="xd-arrow is-long" />
          </div>
          <div class="xd-box is-muted">
            <span class="xd-title">订单服务的查询接口</span>
            <span class="xd-sub">发布方要在线，读到的是最新状态</span>
          </div>
        </div>
      </div>
      <div class="xd-group">
        <span class="xd-group-label">事件携带状态</span>
        <div class="xd-row">
          <div class="xd-box">
            <span class="xd-title">订单服务</span>
            <span class="xd-sub">发布方</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box is-brand">
            <span class="xd-title"><code>orders.paid</code></span>
            <span class="xd-sub">带收货地址与明细快照</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box">
            <span class="xd-title">发货服务</span>
            <span class="xd-sub">消费方</span>
          </div>
          <div class="xd-arrow-label">
            <span>写入</span>
            <span class="xd-arrow is-long" />
          </div>
          <div class="xd-box is-muted">
            <span class="xd-title">本地只读副本</span>
            <span class="xd-sub">发布方下线也能干活，数据可能稍旧</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
