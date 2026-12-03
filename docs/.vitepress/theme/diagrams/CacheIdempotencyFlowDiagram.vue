<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="Idempotency 阶段按（租户、主体、幂等键）去重：先用不存在才写登记处理中标记，执行完换成调用结果；重复调用看到处理中返回冲突，看到结果直接回放" :min-width="820">
    <div class="xd-col">
      <div class="xd-row">
        <div class="xd-box">
          <span class="xd-title">调用进入 Idempotency 阶段</span>
          <span class="xd-sub">已过 Authenticate · Tenant · Authorize · Validate</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box">
          <span class="xd-title">Baggage 有 <code>xihan.idempotency-key</code>？</span>
          <span class="xd-sub">没有：直接放行</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box">
          <span class="xd-title">拼存储键</span>
          <span class="xd-sub"><code>idem:&lt;租户&gt;:&lt;长度&gt;.&lt;主体&gt;:&lt;键&gt;</code></span>
          <span class="xd-sub">不合文法：CACHING_VALIDATION_001</span>
        </div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-row is-top">
        <div class="xd-group is-brand xd-fill">
          <span class="xd-group-label">TryAddAsync 处理中标记成功：首次调用</span>
          <div class="xd-col">
            <div class="xd-box is-left">
              <span class="xd-title">执行 Transaction 及之后的阶段</span>
              <span class="xd-sub">标记存活 InProgressTimeToLive（默认 60 秒）</span>
            </div>
            <div class="xd-box is-left is-brand">
              <span class="xd-title">SetAsync 调用结果，保留 TimeToLive（默认 24 小时）</span>
              <span class="xd-sub">成功与失败都记；操作调用另记操作 ID 与响应</span>
            </div>
            <div class="xd-box is-left is-muted">
              <span class="xd-title">处理器抛出：按值比较删掉自己的标记，异常照常抛出</span>
              <span class="xd-sub">之后的重试会重新执行</span>
            </div>
          </div>
        </div>
        <div class="xd-group xd-fill">
          <span class="xd-group-label">标记已存在：重复调用</span>
          <div class="xd-col">
            <div class="xd-box is-left">
              <span class="xd-title">处理中</span>
              <span class="xd-sub">CACHING_CONFLICT_002</span>
            </div>
            <div class="xd-box is-left is-brand">
              <span class="xd-title">已完成：回放</span>
              <span class="xd-sub">不执行处理器；WasReplayed(context) 为 true</span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">记录属于另一个操作，或响应还原不了</span>
              <span class="xd-sub">CACHING_CONFLICT_003</span>
            </div>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
