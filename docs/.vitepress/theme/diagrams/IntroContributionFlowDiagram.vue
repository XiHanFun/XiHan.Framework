<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="一份改动的路径：动公开契约的先过规范仓库的 RFC 与框架仓库的 ADR，其余直接写实现；都向 dev 发 PR，CI 的各个作业全部通过才进入评审，preview 与 main 只接收发版" :min-width="880">
    <div class="xd-col">
      <div class="xd-row is-top">
        <div class="xd-box is-brand"><span class="xd-title">一项改动</span><span class="xd-sub">缺陷修复、能力、Provider、文档</span></div>
        <span class="xd-arrow" />
        <div class="xd-col">
          <div class="xd-group is-brand">
            <span class="xd-group-label">动公开契约：规范先于实现</span>
            <div class="xd-row">
              <div class="xd-box"><span class="xd-title">RFC</span><span class="xd-sub">framework-spec 的 rfcs/</span></div>
              <span class="xd-arrow is-brand" />
              <div class="xd-box"><span class="xd-title">ADR</span><span class="xd-sub">plans/adr/</span></div>
              <span class="xd-arrow is-brand" />
              <div class="xd-box"><span class="xd-title">实现</span><span class="xd-sub">代码、一致性向量、文档</span></div>
            </div>
          </div>
          <div class="xd-group">
            <span class="xd-group-label">不动公开契约</span>
            <div class="xd-row">
              <div class="xd-box"><span class="xd-title">实现</span><span class="xd-sub">代码、测试、文档同一提交</span></div>
            </div>
          </div>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box is-brand"><span class="xd-title">PR → dev</span><span class="xd-sub">写清改了什么、为什么、怎么验证</span></div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-group">
        <span class="xd-group-label">CI：各作业并行，全部通过才进入评审</span>
        <div class="xd-row">
          <span class="xd-tag">构建、打包与包门禁</span>
          <span class="xd-tag">测试分片：core · integration · database · oracle</span>
          <span class="xd-tag">AOT 冒烟与依赖漏洞清单</span>
          <span class="xd-tag">性能门禁</span>
        </div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-row">
        <div class="xd-box"><span class="xd-title">评审与合并</span><span class="xd-sub">进入 dev</span></div>
        <span class="xd-arrow" />
        <div class="xd-box is-muted"><span class="xd-title">preview · main</span><span class="xd-sub">由 dev 快进，只接收发版</span></div>
      </div>
    </div>
  </XdFigure>
</template>
