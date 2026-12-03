<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="第一个应用的四个文件分别在编译期、启动期与请求期起作用：生成器产出登记代码，内核装配特性，请求穿过管道到达操作" :min-width="760">
    <div class="xd-col">
      <div class="xd-group">
        <span class="xd-group-label">编译期</span>
        <div class="xd-row">
          <div class="xd-col">
            <div class="xd-box"><span class="xd-title">Greet.cs</span><span class="xd-sub">[Operation] 操作契约</span></div>
            <div class="xd-box"><span class="xd-title">AppJsonContext.cs</span><span class="xd-sub">[JsonSerializable] 类型登记</span></div>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box is-brand"><span class="xd-title">Kernel.Generators</span><span class="xd-sub">源生成器，只在编译期运行</span></div>
          <span class="xd-arrow" />
          <div class="xd-box"><span class="xd-title">AddGeneratedOperations()</span><span class="xd-sub">登记代码 + 请求与响应的 JSON Schema</span></div>
        </div>
      </div>
      <div class="xd-group">
        <span class="xd-group-label">启动期</span>
        <div class="xd-row">
          <div class="xd-box"><span class="xd-title">Program.cs</span><span class="xd-sub">AddXiHan · UseFeature</span></div>
          <span class="xd-arrow" />
          <div class="xd-box"><span class="xd-title">求解能力图谱</span><span class="xd-sub">按清单排出装配顺序</span></div>
          <span class="xd-arrow" />
          <div class="xd-box is-brand"><span class="xd-title">GreetingsFeature.Configure</span><span class="xd-sub">登记操作</span></div>
          <span class="xd-arrow" />
          <div class="xd-box"><span class="xd-title">MapXiHanOperations()</span><span class="xd-sub">POST /greetings</span></div>
        </div>
      </div>
      <div class="xd-group">
        <span class="xd-group-label">请求期</span>
        <div class="xd-row">
          <div class="xd-box is-muted"><span class="xd-title">curl</span><span class="xd-sub">POST /greetings</span></div>
          <span class="xd-arrow" />
          <div class="xd-box"><span class="xd-title">UseXiHan()</span><span class="xd-sub">Observe · Resilience · Validate</span></div>
          <span class="xd-arrow" />
          <div class="xd-box is-brand"><span class="xd-title">Handle</span><span class="xd-sub">Greet.HandleAsync</span></div>
          <span class="xd-arrow" />
          <div class="xd-box is-muted"><span class="xd-title">Egress</span><span class="xd-sub">201 或 Problem Details</span></div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
