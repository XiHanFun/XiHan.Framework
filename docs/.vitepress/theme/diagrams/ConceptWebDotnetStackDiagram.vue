<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const layers = [
  { name: "应用", body: "业务特性、操作契约、最小 API 端点", brand: false },
  { name: "XiHan 宿主", body: "Hosting.AspNetCore：AddXiHan · UseXiHan · MapXiHanHealth ｜ Hosting.CommandLine：AddXiHanCommandLine", brand: true },
  { name: "XiHan 内核", body: "Kernel：特性装配、能力图谱、十一个阶段的执行管道", brand: true },
  { name: "ASP.NET Core", body: "Kestrel → 中间件管道 → 路由 → 端点（最小 API、gRPC）", brand: false },
  { name: "通用主机", body: "依赖注入 · 配置 · 日志 · 启动与停止（IHostApplicationBuilder）", brand: false },
  { name: "基础类库", body: "System.Text.Json · HttpClient · 加密 · 集合 · 异步", brand: false },
  { name: ".NET 运行时", body: "类型系统 · 垃圾回收 · JIT 即时编译，或 Native AOT 预先编译成本机代码", brand: false },
];
</script>

<template>
  <XdFigure caption="运行期从下往上逐层建立：框架的内核与宿主建在通用主机和 ASP.NET Core 之上；源生成器与分析器只在构建期参与，不进入运行期" :min-width="820">
    <div class="xd-row is-top">
      <div class="xd-col xd-fill">
        <div v-for="layer in layers" :key="layer.name" class="xd-layer" :class="{ 'is-brand': layer.brand }">
          <span class="xd-layer-name">{{ layer.name }}</span>
          <span class="xd-layer-body">{{ layer.body }}</span>
        </div>
      </div>
      <div class="xd-group build">
        <span class="xd-group-label">构建期（.NET SDK）</span>
        <div class="xd-col">
          <span class="xd-tag">NuGet 还原</span>
          <span class="xd-tag">Roslyn 编译器</span>
          <span class="xd-tag is-brand">Kernel.Generators</span>
          <span class="xd-tag is-brand">Persistence.Generators</span>
          <span class="xd-tag is-brand">Kernel.Analyzers</span>
          <span class="xd-tag">System.Text.Json 源生成</span>
          <span class="xd-tag">请求委托生成器</span>
          <span class="xd-note">生成的代码编进程序集，运行期不再扫描与反射</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.build {
  width: 200px;
}
</style>
