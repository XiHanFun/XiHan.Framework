<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="四种装配的取舍：单实例用内存实现，多实例用 Redis，读多写少再叠两级缓存，后端要用别的语言实现时用远程 Provider" :min-width="820">
    <table class="xd-table">
      <thead>
        <tr>
          <th>维度</th>
          <th>InMemory（Standard 自带）</th>
          <th>+ Redis</th>
          <th>+ Redis + Hybrid</th>
          <th>+ Remote（Experimental）</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>共享缓存、锁、幂等跨实例</td>
          <td><span class="xd-bad">只在本进程</span></td>
          <td><span class="xd-good">跨实例</span></td>
          <td><span class="xd-good">跨实例</span></td>
          <td><span class="xd-good">跨实例</span>（由插件的后端保证）</td>
        </tr>
        <tr>
          <td><code>ICache</code> 读路径</td>
          <td><span class="xd-good">进程内</span></td>
          <td><span class="xd-good">进程内</span>，但各实例互不可见</td>
          <td><span class="xd-good">L1 命中不出进程</span></td>
          <td><span class="xd-good">进程内</span>，各实例互不可见</td>
        </tr>
        <tr>
          <td><code>ICache</code> 跨实例失效</td>
          <td><span class="xd-bad">无</span></td>
          <td><span class="xd-bad">无</span>，靠存活时间</td>
          <td><span class="xd-good">变更通知立即失效</span></td>
          <td><span class="xd-bad">无</span>，靠存活时间</td>
        </tr>
        <tr>
          <td>分区限流存储</td>
          <td><span class="xd-mid">各实例各算各的</span></td>
          <td><span class="xd-good">所有实例共用一份额度</span></td>
          <td><span class="xd-good">同 Redis</span></td>
          <td><span class="xd-bad">不提供</span>，配了规则即装配失败</td>
        </tr>
        <tr>
          <td>键管理、变更通知</td>
          <td><span class="xd-mid">有键管理，无变更通知</span></td>
          <td><span class="xd-good">都有</span></td>
          <td><span class="xd-good">都有</span>（在 L2 上）</td>
          <td><span class="xd-bad">都没有</span></td>
        </tr>
        <tr>
          <td>外部依赖与 AOT</td>
          <td><span class="xd-good">零依赖，AOT 兼容</span></td>
          <td><span class="xd-mid">Redis 服务，不兼容 AOT</span></td>
          <td><span class="xd-mid">同 Redis</span></td>
          <td><span class="xd-mid">插件进程，不兼容 AOT</span></td>
        </tr>
        <tr>
          <td>适合</td>
          <td>单实例、开发、测试</td>
          <td>多实例生产部署</td>
          <td>多实例、读多写少的热点数据</td>
          <td>后端由 .NET 以外的语言实现</td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
