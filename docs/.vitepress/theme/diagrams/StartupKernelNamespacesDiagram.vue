<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const namespaces = [
  { name: "Hosting", sub: "AddXiHan · AppBuilder · App · IFeature · FeatureContext · 健康 · 绑定 · 后台循环", brand: true },
  { name: "Capabilities", sub: "ResolvedGraph · ResolvedNode · ManifestReader", brand: true },
  { name: "Pipeline", sub: "PipelineBuilder · IPipelineMiddleware · IInvocationAccessor · InvocationOrigin", brand: true },
  { name: "Operations", sub: "[Operation] · IOperation · OperationRegistry · IOperationInvoker", brand: true },
  { name: "Diagnostics", sub: "ObserveMiddleware · FrameworkDiagnostics · IAuditSink", brand: false },
  { name: "Resilience", sub: "ResilienceMiddleware · ResiliencePolicy", brand: false },
  { name: "Validation", sub: "ValidationMiddleware · JsonSchemaValidator · QueryRevision", brand: false },
  { name: "Security", sub: "SecurityContext · IPolicy · PermissionRegistry · 出站地址策略", brand: false },
  { name: "Json", sub: "ResultJson · JsonText", brand: false },
  { name: "Plugins", sub: "IPlugin · IPluginHost · PluginContext", brand: false },
];
</script>

<template>
  <XdFigure caption="内核是单个包，按子命名空间分职责：装配、求解、管道与操作是主干，其余提供内置中间件、安全原语、JSON 编码与插件抽象；它向下只依赖原语层" :min-width="860">
    <div class="xd-col">
      <div class="xd-layer">
        <span class="xd-layer-name">宿主包</span>
        <span class="xd-layer-body">Hosting.AspNetCore · Hosting.CommandLine：在 IHostApplicationBuilder 上调用 AddXiHan，另装载配置目录</span>
      </div>
      <span class="xd-arrow is-down center" />
      <div class="xd-group is-brand">
        <span class="xd-group-label">XiHan.Framework.Kernel · Ring 1 · 清单 xihan.kernel.core</span>
        <div class="xd-grid" style="--xd-cols: 5">
          <div v-for="ns in namespaces" :key="ns.name" class="xd-box is-left" :class="{ 'is-brand': ns.brand }">
            <span class="xd-title">{{ ns.name }}</span>
            <span class="xd-sub">{{ ns.sub }}</span>
          </div>
        </div>
        <p class="xd-note">根命名空间另有 KernelCapabilities（能力 ID 与内核清单）、KernelErrors（错误码）、KernelMessages（消息键）</p>
      </div>
      <span class="xd-arrow is-down center" />
      <div class="xd-layer">
        <span class="xd-layer-name">Ring 0</span>
        <span class="xd-layer-body">XiHan.Framework.Primitives：Result · Error · Maybe · InvocationContext · 清单模型 · 管道阶段 · 生命周期状态</span>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.center {
  align-self: center;
}
</style>
