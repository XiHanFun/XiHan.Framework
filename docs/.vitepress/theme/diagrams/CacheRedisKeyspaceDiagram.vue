<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const keys = [
  { key: "<应用的键>", owner: "ISharedCache、ICacheStore 的直接使用者，如 catalog:product:…" },
  { key: "lock:<资源>", owner: "StoreDistributedLock" },
  { key: "idem:<租户>:<长度>.<主体>:<幂等键>", owner: "IdempotencyMiddleware" },
  { key: "ratelimit:<规则名>:<散列>", owner: "RedisRateLimitStore（应用自己求的分区照原样）" },
  { key: "<区>:gen · <区>:gen:<范围> · <区>:entry:…", owner: "GenerationCache<T>，经 Hybrid 时 L2 在这里" },
  { key: "<IDistributedCache 的键>", owner: "CacheStoreDistributedCache，不另加前缀" },
];
</script>

<template>
  <XdFigure caption="一个应用在 Redis 里的全部键都在 KeyPrefix 之下，框架自己的锁、幂等与限流占用固定的子前缀；值前有 1 字节头标明过期方式" :min-width="820">
    <div class="xd-col">
      <div class="xd-group is-brand">
        <span class="xd-group-label">KeyPrefix（默认 xihan:）</span>
        <div class="xd-col">
          <div v-for="item in keys" :key="item.key" class="xd-row">
            <code class="key">{{ item.key }}</code>
            <span class="xd-note xd-fill">{{ item.owner }}</span>
          </div>
        </div>
      </div>
      <div class="xd-row is-top">
        <div class="xd-group xd-fill">
          <span class="xd-group-label">值的编码</span>
          <div class="xd-col">
            <div class="xd-row">
              <span class="xd-tag is-brand">0</span>
              <span class="xd-tag">载荷</span>
              <span class="xd-note">绝对过期：PX 到期</span>
            </div>
            <div class="xd-row">
              <span class="xd-tag is-brand">1</span>
              <span class="xd-tag">8 字节窗口毫秒（小端）</span>
              <span class="xd-tag">载荷</span>
              <span class="xd-note">滑动过期：读取时 EXPIRE 延长</span>
            </div>
          </div>
        </div>
        <div class="xd-group xd-fill">
          <span class="xd-group-label">发布订阅频道</span>
          <div class="xd-col">
            <code class="key">&lt;KeyPrefix&gt;__changes</code>
            <span class="xd-note">写入与删除后发布，带来源标识；PublishChanges = false 时不发布</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.key {
  flex: 0 0 300px;
  font-size: 12px;
}
</style>
