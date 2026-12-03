<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const scopes = ["调用 A 的作用域", "调用 B 的作用域"];
</script>

<template>
  <XdFigure caption="单例全程一个，作用域服务每次调用一个，瞬时服务每次解析一个；寿命长的不能持有寿命短的" :min-width="720">
    <div class="xd-group">
      <span class="xd-group-label">根容器：随应用启动与停止</span>
      <div class="xd-col">
        <div class="xd-box is-brand">
          <span class="xd-title">单例 PriceList</span>
          <span class="xd-sub">整个应用只有这一个实例，所有调用共用</span>
        </div>
        <div class="xd-row is-top">
          <div v-for="scope in scopes" :key="scope" class="xd-group xd-fill">
            <span class="xd-group-label">{{ scope }}</span>
            <div class="xd-col">
              <div class="xd-box">
                <span class="xd-title">作用域 DiscountCalculator</span>
                <span class="xd-sub">本次调用里解析几次都是同一个，调用结束时释放</span>
              </div>
              <div class="xd-row">
                <div class="xd-box is-muted">瞬时 · 第 1 次解析</div>
                <div class="xd-box is-muted">瞬时 · 第 2 次解析</div>
              </div>
            </div>
          </div>
        </div>
        <div class="xd-box is-muted is-left">
          <span class="xd-title">捕获依赖</span>
          <span class="xd-sub">单例的构造函数里注入作用域服务，那个作用域实例就被单例一直攥着，跨调用共享、迟迟不释放；打开作用域校验后容器会直接报错</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
