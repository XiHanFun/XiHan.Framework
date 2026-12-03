<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="内核只管装配与调用的规则，宿主、能力包、插件与协议都围着它接入，彼此不直接引用" :min-width="860">
    <div class="xd-col">
      <div class="xd-group">
        <span class="xd-group-label">宿主：决定应用怎样运行</span>
        <div class="xd-row">
          <span class="xd-tag">Hosting.AspNetCore</span>
          <span class="xd-tag">Hosting.CommandLine</span>
          <span class="xd-tag">通用宿主上直接 AddXiHan</span>
        </div>
      </div>

      <div class="xd-row is-top">
        <div class="xd-group side">
          <span class="xd-group-label">能力包：编译期、同进程</span>
          <div class="xd-col">
            <div class="xd-box is-left">
              <span class="xd-title">默认实现</span>
              <span class="xd-sub">InMemory、FileSystem，清单 role: default</span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">Provider</span>
              <span class="xd-sub">Redis、EF Core、SqlSugar、RabbitMQ …</span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">应用的业务能力包</span>
              <span class="xd-sub">操作、权限码、中间件</span>
            </div>
          </div>
        </div>

        <div class="xd-col is-center link">
          <span class="xd-note">按能力 ID 接入</span>
          <span class="xd-arrow is-brand" />
        </div>

        <div class="xd-box is-brand kernel">
          <span class="xd-title">Kernel</span>
          <span class="xd-sub">读取并校验清单</span>
          <span class="xd-sub">求解能力图谱、选出 Provider</span>
          <span class="xd-sub">十一阶段调用管道与内置中间件</span>
          <span class="xd-sub">特性生命周期与健康</span>
          <span class="xd-sub">操作登记与调用器、安全原语</span>
          <span class="xd-sub">插件宿主抽象 IPluginHost</span>
        </div>

        <div class="xd-col is-center link">
          <span class="xd-note">运行期加载</span>
          <span class="xd-arrow is-left is-brand" />
        </div>

        <div class="xd-group side">
          <span class="xd-group-label">插件：运行期、隔离</span>
          <div class="xd-col">
            <div class="xd-box is-left">
              <span class="xd-title">in-process</span>
              <span class="xd-sub">可收集的 AssemblyLoadContext</span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">wasm</span>
              <span class="xd-sub">wasmtime 沙箱</span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">out-of-process</span>
              <span class="xd-sub">子进程 + 本机 gRPC，任意语言</span>
            </div>
          </div>
        </div>
      </div>

      <div class="xd-group">
        <span class="xd-group-label">协议适配器：把同一份操作发布到不同的线协议</span>
        <div class="xd-row">
          <span class="xd-tag">Protocols.Http</span>
          <span class="xd-tag">Protocols.Grpc</span>
          <span class="xd-tag">Protocols.Mcp</span>
          <span class="xd-tag">Protocols.CloudEvents</span>
          <span class="xd-tag">Protocols.Webhooks</span>
        </div>
      </div>

      <div class="xd-layer">
        <span class="xd-layer-name">Primitives</span>
        <span class="xd-layer-body">Result、Error、InvocationContext、清单模型：所有部件共用的词汇</span>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.side {
  width: 230px;
}

.link {
  align-self: center;
}

.kernel {
  display: flex;
  flex: 1 1 0;
  flex-direction: column;
  justify-content: center;
  gap: 2px;
  min-width: 230px;
}
</style>
