<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="转发命令：xihan 只负责找到项目并起 dotnet run，命令由应用自己的命令行宿主在装配好的应用上执行，输出与退出码原样回到调用方" :min-width="900">
    <div class="xd-col">
      <div class="xd-row is-top">
        <div class="xd-box is-brand is-left">
          <span class="xd-title">xihan graph</span>
          <span class="xd-sub">或 pipeline · operations · invoke</span>
          <span class="xd-sub">或 orders create --name …</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-group">
          <span class="xd-group-label">xihan 进程</span>
          <div class="xd-col">
            <div class="xd-box is-left">
              <span class="xd-title">选项目</span>
              <span class="xd-sub">--project</span>
              <span class="xd-sub">→ 当前目录 xihan.app.json 的 project</span>
              <span class="xd-sub">→ 都没有时交给 dotnet run 自己找</span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">拼命令行</span>
              <span class="xd-sub">简写改写成 invoke &lt;资源&gt;.&lt;动词&gt;</span>
              <span class="xd-sub">--project、--configuration 不转发</span>
            </div>
          </div>
        </div>
        <span class="xd-arrow is-long"><span class="xd-arrow-label">dotnet run … -- graph</span></span>
        <div class="xd-group">
          <span class="xd-group-label">应用进程</span>
          <div class="xd-col">
            <div class="xd-box is-left">
              <span class="xd-title">构建并启动应用</span>
              <span class="xd-sub">--configuration 缺省 Release</span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">Hosting.CommandLine 执行命令</span>
              <span class="xd-sub">读装配出的能力图谱、管道、操作登记表</span>
              <span class="xd-sub">invoke 经完整内核管道</span>
            </div>
          </div>
        </div>
      </div>
      <div class="xd-row">
        <span class="xd-arrow is-left is-long" />
        <div class="xd-box is-muted is-left">
          <span class="xd-title">回到调用方</span>
          <span class="xd-sub">stdout、stderr 逐行转发；退出码就是应用进程的退出码</span>
          <span class="xd-sub">dotnet 启动不了：CLI_UNAVAILABLE_001，退出码 6</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
