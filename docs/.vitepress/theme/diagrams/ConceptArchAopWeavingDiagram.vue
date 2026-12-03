<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="三种织入方式把横切代码放在不同的地方：运行时生成的代理里、编译产物里、统一调用入口的管道里" :min-width="840">
    <div class="xd-grid" style="--xd-cols: 3">
      <div class="xd-group">
        <span class="xd-group-label">运行时代理 / 拦截器</span>
        <div class="xd-col is-center">
          <div class="xd-box">调用方</div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-muted">
            <span class="xd-title">运行时生成的代理</span>
            <span class="xd-sub">按标注或规则执行拦截器</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box">目标服务</div>
          <div class="xd-row tags">
            <span class="xd-tag">粒度到方法</span>
            <span class="xd-tag">依赖反射或动态生成类型</span>
            <span class="xd-tag">只能拦接口或虚方法</span>
          </div>
        </div>
      </div>

      <div class="xd-group">
        <span class="xd-group-label">编译期织入</span>
        <div class="xd-col is-center">
          <div class="xd-box">源代码</div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-muted">
            <span class="xd-title">源生成器或 IL 改写</span>
            <span class="xd-sub">编译时把横切代码写进产物</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box">程序集</div>
          <div class="xd-row tags">
            <span class="xd-tag">运行时没有额外机制</span>
            <span class="xd-tag">对 AOT 友好</span>
            <span class="xd-tag">要能看到生成结果</span>
          </div>
        </div>
      </div>

      <div class="xd-group is-brand">
        <span class="xd-group-label">管道中间件</span>
        <div class="xd-col is-center">
          <div class="xd-box">每一次调用</div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-brand">
            <span class="xd-title">按阶段排好的中间件</span>
            <span class="xd-sub">认证、授权、校验、事务 …</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box">处理器</div>
          <div class="xd-row tags">
            <span class="xd-tag is-brand">顺序可打印</span>
            <span class="xd-tag is-brand">不需要反射</span>
            <span class="xd-tag">要有统一的调用入口</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.tags {
  flex-wrap: wrap;
}
</style>
