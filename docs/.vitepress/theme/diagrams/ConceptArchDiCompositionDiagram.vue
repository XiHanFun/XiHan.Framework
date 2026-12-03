<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="左边由类自己创建依赖，换实现与写测试都要改它；右边由组合根决定实现与寿命，类只声明自己需要什么" :min-width="760">
    <div class="xd-row is-top">
      <div class="xd-group side">
        <span class="xd-group-label">自己创建依赖</span>
        <div class="xd-col is-center">
          <div class="xd-box wide">
            <span class="xd-title">OrderService</span>
            <span class="xd-sub">方法里 <code>new SqlOrderStore(连接串)</code></span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box wide">
            <span class="xd-title">SqlOrderStore</span>
            <span class="xd-sub">实现、配置与寿命都焊死在调用方里</span>
          </div>
          <span class="xd-note">想换实现、想在测试里不连数据库，都得改 OrderService</span>
        </div>
      </div>

      <div class="xd-group is-brand side">
        <span class="xd-group-label">由组合根注入</span>
        <div class="xd-col is-center">
          <div class="xd-box is-muted wide">
            <span class="xd-title">组合根（容器）</span>
            <span class="xd-sub"><code>AddScoped&lt;IOrderStore, SqlOrderStore&gt;()</code></span>
          </div>
          <div class="xd-row">
            <span class="xd-arrow is-down" />
            <span class="xd-note">构造时交进来</span>
          </div>
          <div class="xd-row">
            <div class="xd-box">
              <span class="xd-title">OrderService</span>
              <span class="xd-sub">构造函数要 IOrderStore</span>
            </div>
            <span class="xd-arrow" />
            <div class="xd-box is-brand">
              <span class="xd-title">IOrderStore</span>
              <span class="xd-sub">契约</span>
            </div>
          </div>
          <div class="xd-row">
            <span class="xd-tag">SqlOrderStore：生产</span>
            <span class="xd-tag">FakeOrderStore：测试</span>
          </div>
          <span class="xd-note">换实现只改组合根里的一行</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.side {
  flex: 1 1 0;
  min-width: 340px;
}

.wide {
  min-width: 260px;
}
</style>
