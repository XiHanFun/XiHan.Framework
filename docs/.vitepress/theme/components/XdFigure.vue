<script setup lang="ts">
// 正文图的外框：窄屏时画布横向滚动，图注放在图下方
withDefaults(
  defineProps<{
    /** 图注，一句话说明这张图表达什么 */
    caption: string;
    /** 画布最小宽度（px），窄于它时横向滚动而不是挤压内容 */
    minWidth?: number;
  }>(),
  { minWidth: 560 },
);
</script>

<template>
  <figure class="xd">
    <div class="xd-scroll" tabindex="0" :aria-label="caption">
      <div class="xd-canvas" :style="{ minWidth: `${minWidth}px` }">
        <slot />
      </div>
    </div>
    <figcaption class="xd-caption">{{ caption }}</figcaption>
  </figure>
</template>
