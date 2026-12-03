<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="定义是按名字加版本管理的有向图；实例是定义某个版本的一次执行，走过的节点留下节点实例，等待中的节点挂着书签" :min-width="860">
    <div class="xd-row is-top">
      <div class="xd-group">
        <span class="xd-group-label">设计期：WorkflowDefinition（名字 + 版本）</span>
        <div class="xd-col">
          <div class="xd-box is-brand is-left">
            <span class="xd-title">节点 WorkflowNode</span>
            <span class="xd-sub">ActivityType · Properties</span>
            <span class="xd-sub">RetryPolicy · Timeout · ContinueOnError</span>
            <span class="xd-sub">OutputMappings</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">转移 WorkflowTransition</span>
            <span class="xd-sub">Condition · Priority · IsDefault</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">变量 WorkflowVariableDefinition</span>
            <span class="xd-sub">Name · Required · DefaultValue</span>
          </div>
        </div>
      </div>
      <div class="xd-col is-center">
        <span class="xd-arrow-label">StartAsync</span>
        <span class="xd-arrow is-long" />
        <span class="xd-arrow-label">取最新已发布版本</span>
      </div>
      <div class="xd-group">
        <span class="xd-group-label">运行期：全部落在存储里</span>
        <div class="xd-col">
          <div class="xd-box is-brand is-left">
            <span class="xd-title">实例 WorkflowInstance</span>
            <span class="xd-sub">Status · Variables（JsonObject）</span>
            <span class="xd-sub">CorrelationId · StarterId · Outcome</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">节点实例 WorkflowNodeInstance</span>
            <span class="xd-sub">每执行一个节点一条：Attempt · State · Fault</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">书签 WorkflowBookmark</span>
            <span class="xd-sub">UserTask · Timer · Signal · SubWorkflow · External …</span>
            <span class="xd-sub">被消费时恢复节点</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
