<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="引擎、校验、表达式、活动与轮询器都在抽象包里，Provider 只实现存储、事务与实例锁，所以两种实现的语义一致" :min-width="820">
    <div class="xd-col">
      <div class="xd-layer">
        <span class="xd-layer-name">应用</span>
        <div class="xd-layer-body">
          <span class="xd-tag">操作 / 后台作业</span>
          <span class="xd-tag">自定义活动 IActivity</span>
          <span class="xd-tag">指派规则 IAssigneeProvider</span>
          <span class="xd-tag">结果处理器 IWorkflowOutcomeHandler</span>
        </div>
      </div>
      <div class="xd-layer">
        <span class="xd-layer-name">服务（作用域）</span>
        <div class="xd-layer-body">
          <span class="xd-tag is-brand">IWorkflowDefinitionCatalog</span>
          <span class="xd-tag is-brand">IWorkflowEngine</span>
          <span class="xd-tag is-brand">IWorkflowTaskService</span>
          <span class="xd-tag is-brand">IWorkflowExternalTaskService</span>
        </div>
      </div>
      <div class="xd-layer">
        <span class="xd-layer-name">Workflow.Abstractions</span>
        <div class="xd-layer-body">
          <span class="xd-tag">波次执行与实例锁内推进</span>
          <span class="xd-tag">WorkflowDefinitionValidator</span>
          <span class="xd-tag">表达式求值器</span>
          <span class="xd-tag">活动登记表与内置活动</span>
          <span class="xd-tag">指派解析</span>
          <span class="xd-tag">DueBookmarkPoller</span>
          <span class="xd-tag">workflow.* 事件</span>
        </div>
      </div>
      <div class="xd-layer">
        <span class="xd-layer-name">Provider 契约</span>
        <div class="xd-layer-body">
          <span class="xd-tag">IWorkflowDefinitionStore</span>
          <span class="xd-tag">IWorkflowInstanceStore</span>
          <span class="xd-tag">IWorkflowBookmarkStore</span>
          <span class="xd-tag">IWorkflowTransaction</span>
          <span class="xd-tag">IWorkflowInstanceLock</span>
        </div>
      </div>
      <div class="xd-layer">
        <span class="xd-layer-name">实现</span>
        <div class="xd-layer-body">
          <span class="xd-tag">Workflow.InMemory：有界内存、进程内锁</span>
          <span class="xd-tag">Workflow.Database：仓储、租约行锁</span>
          <span class="xd-tag">自己的 Provider + Workflow.Conformance</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
