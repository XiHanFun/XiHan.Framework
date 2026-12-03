<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const items = [
  { input: "#0 订单 A", check: "通过", result: "Success", ok: true },
  { input: "#1 订单 B", check: "标识已存在", result: "PERSISTENCE_CONFLICT_002", ok: false },
  { input: "#2 订单 C", check: "通过", result: "Success", ok: true },
  { input: "#3 订单 A（批内重复）", check: "同批第二次", result: "PERSISTENCE_CONFLICT_002", ok: false },
];
</script>

<template>
  <XdFigure caption="批量方法逐项校验、通过的项一次写入，结果与入参等长且顺序一一对应；整批成败由处理器的返回决定" :min-width="780">
    <div class="xd-col">
      <table class="xd-table">
        <thead>
          <tr>
            <th>入参（AddRangeAsync）</th>
            <th>逐项校验</th>
            <th>结果列表</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="item in items" :key="item.input">
            <td>{{ item.input }}</td>
            <td><span :class="item.ok ? 'xd-good' : 'xd-bad'">{{ item.check }}</span></td>
            <td><code>{{ item.result }}</code></td>
          </tr>
        </tbody>
      </table>
      <div class="xd-row is-top">
        <div class="xd-box xd-fill">
          <span class="xd-title">#0、#2 一次写入本次事务</span>
          <span class="xd-sub">写入阶段的失败对这次写入的全部项统一报告</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-col xd-fill">
          <div class="xd-box is-brand">
            <span class="xd-title">处理器返回失败项的错误</span>
            <span class="xd-sub">整批回滚，全有或全无</span>
          </div>
          <div class="xd-box">
            <span class="xd-title">处理器收集失败项、返回成功</span>
            <span class="xd-sub">通过的项随调用提交，部分成功</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
