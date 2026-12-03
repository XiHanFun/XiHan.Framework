<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="两种内置存储的取舍：开发与单实例用内存，生产留痕与多实例共享用数据库" :min-width="680">
    <table class="xd-table">
      <thead>
        <tr>
          <th>维度</th>
          <th>Auditing.InMemory</th>
          <th>Auditing.Database</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>清单角色</td>
          <td><code>role: default</code></td>
          <td><code>role: provider</code>，装配即顶替内存实现</td>
        </tr>
        <tr>
          <td>依赖</td>
          <td>只有内核</td>
          <td><code>persistence.relational@1</code></td>
        </tr>
        <tr>
          <td>重启后</td>
          <td><span class="xd-bad">全部丢失</span></td>
          <td><span class="xd-good">保留</span></td>
        </tr>
        <tr>
          <td>多实例</td>
          <td><span class="xd-bad">各存各的</span></td>
          <td><span class="xd-good">共用一张表</span></td>
        </tr>
        <tr>
          <td>写入</td>
          <td>锁内追加，立即可查</td>
          <td>进队列，后台按批落库，有延迟</td>
        </tr>
        <tr>
          <td>满了怎么办</td>
          <td><span class="xd-mid">丢最旧的</span>（<code>Capacity</code>）</td>
          <td><span class="xd-mid">丢新到的</span>并计数（<code>QueueCapacity</code>）</td>
        </tr>
        <tr>
          <td>查询</td>
          <td>遍历缓冲，适合几千条</td>
          <td>按索引查表，适合长期数据</td>
        </tr>
        <tr>
          <td>适用</td>
          <td>开发、测试、只看近期的单实例</td>
          <td>生产、合规留存、管理界面</td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
