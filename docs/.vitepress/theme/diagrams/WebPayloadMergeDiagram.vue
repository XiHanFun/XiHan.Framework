<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="路由值、请求体与查询串按这个顺序合并成一个 JSON 对象，同名字段先写入的胜出，再交给 Validate 阶段校验与解码" :min-width="820">
    <div class="xd-row">
      <div class="xd-col">
        <div class="xd-box is-left is-brand">
          <span class="xd-title">路由值 <span class="xd-tag is-brand">先</span></span>
          <span class="xd-sub"><code>/orders/0f8f…:cancel</code> → <code>id</code></span>
          <span class="xd-sub">按属性类型写成 JSON 值</span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">JSON 请求体 <span class="xd-tag">其次</span></span>
          <span class="xd-sub"><code>{"id":"0000…","reason":"late"}</code></span>
          <span class="xd-sub">只有 POST、PUT、PATCH 读；必须是 JSON 对象</span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">查询串 <span class="xd-tag">最后</span></span>
          <span class="xd-sub"><code>?reason=other</code></span>
          <span class="xd-sub">多值或集合属性写成数组</span>
        </div>
      </div>
      <div class="xd-arrow-label">
        <span>同名（不区分大小写）</span>
        <span>只取第一次出现</span>
        <span class="xd-arrow is-long" />
      </div>
      <div class="xd-box is-brand">
        <span class="xd-title">合并后的载荷</span>
        <span class="xd-sub"><code>{"id":"0f8f…","reason":"late"}</code></span>
      </div>
      <span class="xd-arrow" />
      <div class="xd-col">
        <div class="xd-box">
          <span class="xd-title">Validate 阶段</span>
          <span class="xd-sub">Schema 校验 → 解码 → 自校验</span>
        </div>
        <span class="xd-note">绑定发生在授权之后：没有权限的请求不读请求体</span>
      </div>
    </div>
  </XdFigure>
</template>
