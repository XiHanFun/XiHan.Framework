<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="数据库实现把写入与落库拆开：调用路径只入队，后台循环攒批后在自己的工作单元里一次写入，失败只计数不重试" :min-width="860">
    <div class="xd-col">
      <div class="xd-row is-top">
        <div class="xd-group">
          <span class="xd-group-label">调用路径（不等待存储）</span>
          <div class="xd-col">
            <div class="xd-box">
              <span class="xd-title">WriteAsync</span>
              <span class="xd-sub"><code>LogEvents</code> 时先写一行日志</span>
            </div>
            <span class="xd-arrow is-down" />
            <div class="xd-box is-brand">
              <span class="xd-title">有界队列</span>
              <span class="xd-sub">容量 <code>QueueCapacity</code></span>
            </div>
            <div class="xd-box is-muted">
              <span class="xd-title">满了或已停止</span>
              <span class="xd-sub">丢弃新到的 · <code>DroppedCount</code> + 1 · 10 秒最多一条警告</span>
            </div>
          </div>
        </div>
        <span class="xd-arrow-label">
          <span>攒够 BatchSize</span>
          <span class="xd-arrow is-long" />
          <span>或 FlushInterval 到</span>
        </span>
        <div class="xd-group is-brand">
          <span class="xd-group-label">后台刷写（与 FlushAsync 互斥、串行）</span>
          <div class="xd-col">
            <div class="xd-box">
              <span class="xd-title">取出一批</span>
              <span class="xd-sub">每条分配 <code>Sequence</code> = max(上一个 + 1, UTC 刻度)</span>
            </div>
            <span class="xd-arrow is-down" />
            <div class="xd-box">
              <span class="xd-title">新作用域 · 不带租户的工作单元</span>
              <span class="xd-sub"><code>IRepository&lt;AuditRecord, Guid&gt;.AddRangeAsync</code></span>
            </div>
            <div class="xd-row">
              <span class="xd-tag is-brand">成功：PersistedCount</span>
              <span class="xd-tag">异常或逐项被拒：FailedCount，丢弃该批</span>
            </div>
          </div>
        </div>
      </div>
      <div class="xd-row">
        <div class="xd-box is-muted">
          <span class="xd-title">停止</span>
          <span class="xd-sub">停循环 → 停止接收 → 刷完队列里剩余的事件</span>
        </div>
        <div class="xd-box is-muted">
          <span class="xd-title">查询</span>
          <span class="xd-sub">只读工作单元 · 按 <code>Sequence</code> 升序 · 多取一条判断下一页</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
