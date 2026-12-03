<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="绑定从两个来源解析，按清单核对，合格的交给特性，不合格的在 AddXiHan 时让启动失败" :min-width="860">
    <div class="xd-row">
      <div class="xd-col">
        <div class="xd-box is-left">
          <span class="xd-title"><code>SERVICE_BINDING_ROOT</code> 目录</span>
          <span class="xd-sub">每个子目录一个绑定，文件是属性</span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title"><code>XiHan:Bindings:&lt;名字&gt;</code></span>
          <span class="xd-sub">同名时整体覆盖目录来源</span>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-box">
        <span class="xd-title"><code>BindingResolver</code></span>
        <span class="xd-sub">装配时解析一次</span>
        <span class="xd-sub">大小与条目数有上限</span>
      </div>
      <span class="xd-arrow" />
      <div class="xd-box">
        <span class="xd-title"><code>BindingRules</code></span>
        <span class="xd-sub">按清单顺序核对</span>
        <span class="xd-sub">有没有 · 类型</span>
      </div>
      <span class="xd-arrow" />
      <div class="xd-col">
        <div class="xd-box is-brand is-left">
          <span class="xd-title"><code>GetBinding</code> / <code>FindBinding</code></span>
          <span class="xd-sub">特性在 <code>Configure</code> 里取 <code>BindingValue</code></span>
          <span class="xd-sub">Provider 用主值与凭据覆盖配置节</span>
        </div>
        <div class="xd-box is-muted is-left">
          <span class="xd-title">启动失败</span>
          <span class="xd-sub"><code>KERNEL_HOSTING_001</code>：缺必需绑定、类型不符</span>
          <span class="xd-sub"><code>KERNEL_HOSTING_005</code>：目录超出上限</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
