<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const declarations = [
  { code: "Id", note: "主键" },
  { code: "ConcurrencyStamp", note: "并发戳，长度 32" },
  { code: "[StringLength(n)]", note: "字符串长度 n" },
  { code: "[LongText]", note: "长文本列" },
  { code: "DateTimeOffset", note: "按 UTC 时刻往返" },
  { code: "int? / string?", note: "可空列" },
  { code: "[EntityIndex(…)]", note: "索引，名字按规则推出" },
  { code: "ISoftDeletable + IsUnique", note: "部分唯一索引" },
];
</script>

<template>
  <XdFigure caption="列与索引声明在实体上，只用与 ORM 无关的注解；两个关系型 Provider 各自翻译，建出同样的列长度与同名索引" :min-width="760">
    <div class="xd-row is-top">
      <div class="xd-group decl">
        <span class="xd-group-label">实体（只引用 Persistence.Abstractions）</span>
        <div class="xd-col">
          <div v-for="item in declarations" :key="item.code" class="xd-row line">
            <code>{{ item.code }}</code>
            <span class="xd-note">{{ item.note }}</span>
          </div>
        </div>
      </div>
      <div class="xd-col is-center mid">
        <span class="xd-arrow is-long" />
      </div>
      <div class="xd-col xd-fill">
        <div class="xd-box is-left">
          <span class="xd-title">EF Core</span>
          <span class="xd-sub"><code>modelBuilder.ApplyPersistenceConventions(Database)</code></span>
          <span class="xd-sub">并发令牌、TenantId / IsDeleted 索引、HasIndex + HasFilter、SQLite 上的 UTC ticks 列、租户查询过滤器</span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">SqlSugar</span>
          <span class="xd-sub"><code>SqlSugarConventions.Apply(config)</code> + <code>SqlSugarConventions.InitTables(client, types)</code></span>
          <span class="xd-sub">列长度与可空、DateTimeOffset 转换器、SugarIndex、建表后补建部分唯一索引</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box is-brand">
          <span class="xd-title">同样的表结构</span>
          <span class="xd-sub">同名索引（如 <code>UX_OrderNote_TeId_Ti</code>），换 Provider 不改实体</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.decl {
  width: 300px;
}

.line {
  justify-content: space-between;
}

.mid {
  justify-content: center;
}
</style>
