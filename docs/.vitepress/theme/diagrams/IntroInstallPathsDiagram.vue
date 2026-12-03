<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="三种取得框架包的方式：只用框架选 NuGet，要调试框架源码选源码引用，要验证没发布的改动选本地包源" :min-width="720">
    <div class="xd-row is-top">
      <div class="xd-col xd-fill">
        <div class="xd-box is-brand"><span class="xd-title">从 NuGet 安装</span><span class="xd-sub">推荐，只用框架</span></div>
        <span class="xd-arrow is-down" />
        <div class="xd-box is-left"><code>dotnet add package</code><span class="xd-sub">PackageReference</span></div>
      </div>
      <div class="xd-col xd-fill">
        <div class="xd-box"><span class="xd-title">从源码引用</span><span class="xd-sub">同时调试框架源码</span></div>
        <span class="xd-arrow is-down" />
        <div class="xd-box is-left"><code>git clone</code> + 子模块<span class="xd-sub">ProjectReference</span></div>
      </div>
      <div class="xd-col xd-fill">
        <div class="xd-box"><span class="xd-title">本地包源</span><span class="xd-sub">验证还没发布的改动</span></div>
        <span class="xd-arrow is-down" />
        <div class="xd-box is-left"><code>dotnet pack</code> + <code>nuget.config</code><span class="xd-sub">PackageReference</span></div>
      </div>
    </div>
    <div class="xd-col is-center">
      <span class="xd-arrow is-down" />
      <div class="xd-box is-muted"><span class="xd-title">你的应用项目</span><span class="xd-sub">代码完全相同，只是包从哪里来不同</span></div>
    </div>
  </XdFigure>
</template>
