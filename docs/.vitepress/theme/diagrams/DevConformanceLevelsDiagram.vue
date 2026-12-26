<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="四道关各守一层：规范向量守输入输出确定的规则，.NET 套件与黑盒套件守实现的行为，架构门禁守仓库的结构" :min-width="860">
    <div class="xd-grid" style="--xd-cols: 4">
      <div class="xd-group">
        <span class="xd-group-label">规范向量</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title">spec/conformance/vectors</span>
            <span class="xd-sub">文法、换算、判定表的合法与非法样例，语言中立</span>
          </div>
          <span class="xd-tag">SpecVectors.Read（框架仓库）</span>
          <span class="xd-tag">xihan-conformance vectors</span>
          <span class="xd-tag">各语言 SDK 的单元测试</span>
        </div>
      </div>
      <div class="xd-group is-brand">
        <span class="xd-group-label">.NET 一致性套件</span>
        <div class="xd-col">
          <div class="xd-box is-left is-brand">
            <span class="xd-title">&lt;领域&gt;.Conformance</span>
            <span class="xd-sub">xUnit v3 抽象测试类，Provider 继承基类</span>
          </div>
          <span class="xd-tag">默认实现</span>
          <span class="xd-tag">框架的 Provider</span>
          <span class="xd-tag">你的 Provider</span>
        </div>
      </div>
      <div class="xd-group">
        <span class="xd-group-label">插件黑盒套件</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title">Plugins.Conformance · xihan plugin verify</span>
            <span class="xd-sub">以宿主身份启动插件，按协议核对，用例相同</span>
          </div>
          <span class="xd-tag">.NET 插件</span>
          <span class="xd-tag">其他语言的进程外插件</span>
          <span class="xd-tag">Wasm 模块</span>
        </div>
      </div>
      <div class="xd-group">
        <span class="xd-group-label">架构门禁</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title">Architecture.Tests · Kernel.Analyzers</span>
            <span class="xd-sub">依赖方向、命名、本地化、公开面、批量优先</span>
          </div>
          <span class="xd-tag">框架仓库的每个正式包</span>
          <span class="xd-tag">samples/ 下的示例</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
