<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const inputs = [
  "[Operation] 类 + IOperation<TRequest, TResponse>",
  "JsonSerializerContext 的 [JsonSerializable]",
  "[assembly: OperationDefaults]（可选）",
  "DataAnnotations 与 XML 文档注释",
  "MSBuild RootNamespace",
];
const consumers = ["Validate 阶段", "HTTP · OpenAPI", "gRPC", "MCP tool", "命令行", "AI 工具"];
</script>

<template>
  <XdFigure caption="生成器在编译期把操作的特性、序列化上下文与注解折成登记代码和 JSON Schema；运行期内核与各协议只读登记表，不用反射" :min-width="880">
    <div class="xd-row">
      <div class="xd-group">
        <span class="xd-group-label">输入（当前项目）</span>
        <div class="xd-col">
          <span v-for="input in inputs" :key="input" class="xd-tag">{{ input }}</span>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-col is-center">
        <div class="xd-box is-brand">
          <span class="xd-title">OperationGenerator</span>
          <span class="xd-sub">编译期 · XHG001～XHG007</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box is-left">
          <span class="xd-title">GeneratedOperations.g.cs</span>
          <span class="xd-sub">Add&lt;类名&gt;(this FeatureContext)</span>
          <span class="xd-sub">AddGeneratedOperations(this FeatureContext)</span>
          <span class="xd-sub">OperationContract + JsonTypeInfo + OperationSchema</span>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-col is-center">
        <div class="xd-box">
          <span class="xd-title">特性 Configure</span>
          <span class="xd-sub">context.AddGeneratedOperations()</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box is-brand">
          <span class="xd-title">OperationRegistry</span>
          <span class="xd-sub">OperationDescriptor.Schema</span>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-group">
        <span class="xd-group-label">运行期读 Schema</span>
        <div class="xd-col">
          <span v-for="consumer in consumers" :key="consumer" class="xd-tag">{{ consumer }}</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
