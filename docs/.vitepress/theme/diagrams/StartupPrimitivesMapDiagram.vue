<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const groups = [
  { name: "结果与错误", types: ["Result", "Result<T>", "Error", "ErrorCode", "FrameworkException", "ResultMessages"] },
  { name: "可选值与标识", types: ["Maybe", "Maybe<T>", "TypedId<TTag, TValue>", "ITypedId<TValue>"] },
  { name: "调用上下文", types: ["InvocationContext", "BaggageKeys", "TraceParent", "DeadlineText", "TimestampText"] },
  { name: "消息与本地化", types: ["MessageTemplate", "MessageArguments", "MessageKeyExtensions", "IMessageResolver", "MessageScope"] },
  { name: "状态与阶段", types: ["LifecycleState", "LifecycleStateExtensions", "PipelineStage", "PipelineStageExtensions"] },
  { name: "稳定性与框架信息", types: ["Stability", "ApiLevelAttribute", "FrameworkInfo"] },
  { name: "文本与文法", types: ["OperationId", "UnicodeText", "Redaction"] },
];

const manifests = ["Manifest", "CapabilityDeclaration", "CapabilityRequirement", "Binding", "Contributions", "PipelineContribution", "ConfigContribution", "ManifestKind", "ManifestRole", "PluginIsolation", "ManifestId", "CapabilityId", "ActivationEvent", "ManifestMessages"];
</script>

<template>
  <XdFigure caption="原语层的公开类型按用途分成八组，全部是 Stable，只有节点角色的文法与清单的 NodeRoles 是 Preview；上面的每一层都依赖它，它不依赖任何包" :min-width="860">
    <div class="xd-col">
      <div class="xd-layer">
        <span class="xd-layer-name">上层</span>
        <span class="xd-layer-body">Kernel · Domain 与各 .Abstractions · 实现包 · 宿主 · 协议 · 插件 · 组合包 · 各语言 SDK 的同名原语</span>
      </div>
      <span class="xd-arrow is-down center" />
      <div class="xd-group is-brand">
        <span class="xd-group-label">XiHan.Framework.Primitives · Ring 0 · 零依赖 · 零反射 · 只增不改</span>
        <div class="xd-grid" style="--xd-cols: 4">
          <div v-for="group in groups" :key="group.name" class="xd-box is-left">
            <span class="xd-title">{{ group.name }}</span>
            <span class="xd-sub types">
              <code v-for="type in group.types" :key="type">{{ type }}</code>
            </span>
          </div>
          <div class="xd-box is-left is-brand">
            <span class="xd-title">清单模型 · Manifests</span>
            <span class="xd-sub types">
              <code v-for="type in manifests" :key="type">{{ type }}</code>
              <code>NodeRoleName</code><span class="xd-tag">Preview</span>
            </span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.center {
  align-self: center;
}

.types {
  display: flex;
  flex-wrap: wrap;
  gap: 2px 8px;
  align-items: center;
}
</style>
