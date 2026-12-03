<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="小项目一个项目、按目录分特性；大项目把能力包、装配与宿主拆成项目，依赖只朝一个方向：宿主引用装配项目，装配项目引用能力包与 Provider，能力包只引用框架的抽象包" :min-width="860">
    <div class="xd-row is-top">
      <div class="xd-group small">
        <span class="xd-group-label">小项目：一个项目</span>
        <div class="xd-col">
          <div class="xd-box is-brand"><span class="xd-title">Shop.csproj</span><span class="xd-sub">Program.cs · appsettings.json · xihan.app.json</span></div>
          <span class="xd-arrow is-down" />
          <div class="xd-row">
            <div class="xd-box"><span class="xd-title">Orders/</span><span class="xd-sub">OrdersFeature</span></div>
            <div class="xd-box"><span class="xd-title">Catalog/</span><span class="xd-sub">CatalogFeature</span></div>
          </div>
          <span class="xd-note">一个目录一个特性，宿主里逐个 UseFeature</span>
        </div>
      </div>
      <div class="xd-col mid">
        <span class="xd-note">再出现一个宿主、<br />多一个团队时拆分</span>
        <span class="xd-arrow is-long" />
      </div>
      <div class="xd-group xd-fill">
        <span class="xd-group-label">大项目：多个项目</span>
        <div class="xd-col">
          <div class="xd-row">
            <div class="xd-box is-brand"><span class="xd-title">Shop.Host</span><span class="xd-sub">Web 宿主</span></div>
            <div class="xd-box is-brand"><span class="xd-title">Shop.Cli</span><span class="xd-sub">命令行与 MCP stdio</span></div>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box"><span class="xd-title">Shop.Composition</span><span class="xd-sub">UseShop()：组合包、Provider、DbContext、能力包</span></div>
          <span class="xd-arrow is-down" />
          <div class="xd-row">
            <div class="xd-box"><span class="xd-title">Shop.Orders</span><span class="xd-sub">能力包</span></div>
            <div class="xd-box"><span class="xd-title">Shop.Catalog</span><span class="xd-sub">能力包</span></div>
            <div class="xd-box is-muted"><span class="xd-title">Shop.Catalog.Contracts</span><span class="xd-sub">可选：供别的能力包调用</span></div>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-muted"><span class="xd-title">框架的抽象包</span><span class="xd-sub">Domain · Persistence.Abstractions · Security.Abstractions …</span></div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.small {
  width: 280px;
}

.mid {
  align-items: center;
  justify-content: center;
}
</style>
