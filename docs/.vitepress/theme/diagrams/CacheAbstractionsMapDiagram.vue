<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const areas = [
  { name: "Stores", brand: true, items: ["ICacheStore", "CacheKey", "CacheEntryOptions", "CacheEntry", "ICacheStoreInspector", "ICacheChangeFeed"] },
  { name: "Caches", brand: true, items: ["ICache", "ISharedCache", "SerializingCache", "InFlightLoadTable", "GenerationCache<T>", "ICacheInspector"] },
  { name: "Serialization", brand: false, items: ["ICacheSerializer", "JsonCacheSerializer", "CacheSerializerRegistration", "CacheTypeInfoSource"] },
  { name: "Locking", brand: false, items: ["IDistributedLock", "StoreDistributedLock", "LockHandle", "LockOptions", "DistributedLockExtensions"] },
  { name: "Idempotency", brand: false, items: ["IdempotencyMiddleware", "IdempotencyOptions"] },
  { name: "RateLimiting", brand: false, items: ["IRateLimitStore", "RateLimit", "RateLimitRule", "RateLimitingOptions", "RateLimitMiddleware", "IdentityRateLimitMiddleware"] },
  { name: "Distributed", brand: false, items: ["CacheStoreDistributedCache", "AddXiHanDistributedCache"] },
  { name: "（根命名空间）", brand: false, items: ["CachingCapabilities", "CachingErrors", "CachingMessages"] },
];
</script>

<template>
  <XdFigure caption="抽象包按命名空间分区：Provider 实现 Stores 里的 ICacheStore（可选再实现 IRateLimitStore），其余各区都由本包建在它之上" :min-width="820">
    <div class="xd-grid" style="--xd-cols: 4">
      <div v-for="area in areas" :key="area.name" class="xd-group" :class="{ 'is-brand': area.brand }">
        <span class="xd-group-label">{{ area.name }}</span>
        <div class="xd-col">
          <span v-for="item in area.items" :key="item" class="xd-tag" :class="{ 'is-brand': area.brand && item === area.items[0] }">{{ item }}</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
