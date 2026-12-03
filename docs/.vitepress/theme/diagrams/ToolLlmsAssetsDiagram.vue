<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="文档站构建时从同一批 Markdown 源文件现算出机读资产：先把只给页面看的写法压平，再写出每页 .md、索引、全站正文与两个分册" :min-width="860">
    <div class="xd-row">
      <div class="xd-box is-left">
        <span class="xd-title">docs/**/*.md</span>
        <span class="xd-sub">站点源文件</span>
        <span class="xd-sub">与页面同一份</span>
      </div>
      <span class="xd-arrow" />
      <div class="xd-box is-brand is-left">
        <span class="xd-title">压平</span>
        <span class="xd-sub">图组件 → 「&gt; 图：图注」</span>
        <span class="xd-sub">&lt;code v-pre&gt;、徽章 → 行内代码</span>
        <span class="xd-sub">[[toc]] 去掉；围栏代码原样</span>
      </div>
      <span class="xd-arrow" />
      <div class="xd-col">
        <div class="xd-box is-left">
          <span class="xd-title">/&lt;页面路径&gt;.md</span>
          <span class="xd-sub">每页一份，首行「来源：页面地址」</span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">/llms.txt</span>
          <span class="xd-sub">索引：按栏目列出每页标题、地址、一句话摘要</span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">/llms-full.txt</span>
          <span class="xd-sub">全站正文</span>
        </div>
        <div class="xd-row">
          <div class="xd-box is-left">
            <span class="xd-title">/llms-guide.txt</span>
            <span class="xd-sub">教程：侧栏各章</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">/llms-packages.txt</span>
            <span class="xd-sub">包参考</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
