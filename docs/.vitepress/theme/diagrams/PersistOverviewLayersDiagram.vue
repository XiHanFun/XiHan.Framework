<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="操作只依赖 Persistence.Abstractions 的契约，Transaction 阶段管事务，Provider 把契约落到具体存储上" :min-width="760">
    <div class="xd-row is-top">
      <div class="xd-col xd-fill">
        <div class="xd-layer is-brand">
          <span class="xd-layer-name">操作</span>
          <span class="xd-layer-body"><code>IOperation</code> 注入 <code>IRepository&lt;TEntity, TKey&gt;</code>、<code>IIdGenerator&lt;TKey&gt;</code>，只写业务判断</span>
        </div>
        <div class="xd-layer">
          <span class="xd-layer-name">契约</span>
          <span class="xd-layer-body">Persistence.Abstractions：仓储、<code>EntityQuery</code>、<code>IUnitOfWork</code>、协议约定、实体过滤器、错误码</span>
        </div>
        <div class="xd-row is-top">
          <div class="xd-box xd-fill">
            <span class="xd-title">Persistence.InMemory</span>
            <span class="xd-sub">role: default · 进程内存</span>
          </div>
          <div class="xd-box xd-fill">
            <span class="xd-title">Persistence.EntityFrameworkCore</span>
            <span class="xd-sub">应用自己的 DbContext</span>
          </div>
          <div class="xd-box xd-fill">
            <span class="xd-title">Persistence.SqlSugar</span>
            <span class="xd-sub">ISqlSugarClient</span>
          </div>
        </div>
        <div class="xd-layer">
          <span class="xd-layer-name">存储</span>
          <span class="xd-layer-body">进程内的表 · EF Core 驱动支持的数据库 · SqlSugar 支持的数据库</span>
        </div>
      </div>
      <div class="xd-group side">
        <span class="xd-group-label">执行管道</span>
        <div class="xd-col">
          <span class="xd-tag">Tenant：写入当前租户</span>
          <span class="xd-tag">Authorize</span>
          <span class="xd-tag">Validate</span>
          <span class="xd-tag is-brand">Transaction：开工作单元</span>
          <span class="xd-tag">Handle：执行操作</span>
          <span class="xd-note">成功则派发领域事件并提交，失败回滚</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.side {
  width: 220px;
}
</style>
