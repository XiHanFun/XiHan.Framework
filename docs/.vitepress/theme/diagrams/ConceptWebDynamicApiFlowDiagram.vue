<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const phases = [
  {
    name: "编译期",
    brand: false,
    title: "Kernel.Generators",
    lines: ["读 [Operation] 类与序列化上下文", "生成 GeneratedOperations 与 JSON Schema", "契约写错报 XHG 诊断"],
  },
  {
    name: "启动期",
    brand: true,
    title: "登记与映射",
    lines: ["特性调用 AddGeneratedOperations()", "操作登记表核对 ID 唯一、权限已登记", "MapXiHanOperations() 推导路由，冲突即失败"],
  },
  {
    name: "运行期",
    brand: false,
    title: "调用",
    lines: ["路由命中，载荷交给调用器", "内核管道：认证、授权、校验、事务", "HandleAsync 返回 Result"],
  },
];
</script>

<template>
  <XdFigure caption="框架的动态 API 分三步完成：编译期生成登记代码与 Schema，启动期登记并推导路由，运行期按路由调用；不扫描程序集、不用反射" :min-width="820">
    <div class="xd-row is-top">
      <template v-for="(phase, index) in phases" :key="phase.name">
        <span v-if="index > 0" class="xd-arrow" />
        <div class="xd-group xd-fill" :class="{ 'is-brand': phase.brand }">
          <span class="xd-group-label">{{ phase.name }}</span>
          <div class="xd-box is-left">
            <span class="xd-title">{{ phase.title }}</span>
            <span v-for="line in phase.lines" :key="line" class="xd-sub">{{ line }}</span>
          </div>
        </div>
      </template>
    </div>
    <div class="xd-note">操作登记表变化时（插件在运行期加载或卸载），端点随之重建，不需要重启</div>
  </XdFigure>
</template>
