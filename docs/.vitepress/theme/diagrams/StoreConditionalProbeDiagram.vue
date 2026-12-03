<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="不覆盖写入放行之前先探明服务认不认 If-None-Match；状态只往前走，配置问题在启动时暴露，连不上时照常启动并在后台重试" :min-width="780">
    <div class="xd-col">
      <div class="xd-row">
        <div class="xd-box is-muted">
          <span class="xd-title">启动或建出命名实例</span>
          <span class="xd-sub">ConditionalWrites = true</span>
        </div>
        <span class="xd-arrow-label">探测<span class="xd-arrow is-long" /></span>
        <div class="xd-box is-left">
          <span class="xd-title">HealthBucket 里的 .xihan/probe/conditional-write</span>
          <span class="xd-sub">带 If-None-Match: * 写两次，第二次必须被拒（412）</span>
          <span class="xd-sub">也探分片上传的条件完成；探测键写入后保留，桶里只多一个空对象</span>
        </div>
        <span class="xd-fill" />
      </div>
      <div class="xd-grid" style="--xd-cols: 4">
        <div class="xd-box is-brand">
          <span class="xd-title">已确认</span>
          <span class="xd-sub xd-good">不覆盖写入放行</span>
        </div>
        <div class="xd-box">
          <span class="xd-title">尚未确认（连不上）</span>
          <span class="xd-sub">照常启动，后台退避重试</span>
          <span class="xd-sub xd-mid">期间不覆盖写入：OBJECTSTORAGE_UNAVAILABLE_004</span>
        </div>
        <div class="xd-box">
          <span class="xd-title">不认条件写入</span>
          <span class="xd-sub">启动失败或不建实例</span>
          <span class="xd-sub xd-bad">OBJECTSTORAGE_UNAVAILABLE_003</span>
        </div>
        <div class="xd-box">
          <span class="xd-title">被拒绝 / 桶不存在</span>
          <span class="xd-sub">启动失败或不建实例</span>
          <span class="xd-sub xd-bad">OBJECTSTORAGE_DENIED_002 / NOTFOUND_001</span>
        </div>
      </div>
      <span class="xd-note">ConditionalWrites = false：不探测，凡是 Overwrite = false 的写入与分片上传一律返回 OBJECTSTORAGE_UNAVAILABLE_003；覆盖写入不受影响</span>
    </div>
  </XdFigure>
</template>
