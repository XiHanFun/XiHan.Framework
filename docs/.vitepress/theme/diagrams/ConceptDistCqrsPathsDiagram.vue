<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="写路径经可写工作单元与聚合落到主库，再由事件异步更新读模型；读路径经只读工作单元，读从库或读模型" :min-width="820">
    <div class="xd-col">
      <div class="xd-group">
        <span class="xd-group-label">写路径（命令）</span>
        <div class="xd-row">
          <div class="xd-box">
            <span class="xd-title">操作</span>
            <span class="xd-sub"><code>create</code> · <code>update</code> · <code>delete</code> · 自定义动词</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box">
            <span class="xd-title">可写工作单元</span>
            <span class="xd-sub">第一次写入时开事务</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box">
            <span class="xd-title">聚合 + 仓储</span>
            <span class="xd-sub">检查不变量，记领域事件</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box is-brand">
            <span class="xd-title">主库</span>
            <span class="xd-sub">业务行 + 发件箱行</span>
          </div>
        </div>
        <div class="xd-row async">
          <div class="xd-box is-muted">
            <span class="xd-title">发件箱投递循环</span>
            <span class="xd-sub">提交之后发到代理</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box is-muted">
            <span class="xd-title">投影处理器</span>
            <span class="xd-sub">应用写的 <code>IMessageHandler</code>，幂等</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box is-muted">
            <span class="xd-title">读模型</span>
            <span class="xd-sub">反范式表 · 搜索索引 · 缓存</span>
          </div>
        </div>
      </div>
      <div class="xd-group">
        <span class="xd-group-label">读路径（查询）</span>
        <div class="xd-row">
          <div class="xd-box">
            <span class="xd-title">操作</span>
            <span class="xd-sub"><code>get</code> · <code>list</code> · <code>ReadOnly = true</code></span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box">
            <span class="xd-title">只读工作单元</span>
            <span class="xd-sub">不开事务，拒绝写入</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box">
            <span class="xd-title">查询</span>
            <span class="xd-sub"><code>EntityQuery</code> 或 Provider 客户端投影</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box is-brand">
            <span class="xd-title">从库 / 读模型</span>
            <span class="xd-sub">落后于主库，最终一致</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.async {
  margin-top: 10px;
  justify-content: flex-end;
}
</style>
