<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="四个消息 Provider 的取舍：内存代理只用于单进程，RabbitMQ 是轻量的工作队列，Kafka 能保序与重放，Redis 适合部署里只有 Redis 的团队" :min-width="900">
    <table class="xd-table">
      <thead>
        <tr>
          <th>维度</th>
          <th>InMemory（Standard 自带）</th>
          <th>RabbitMQ</th>
          <th>Kafka</th>
          <th>Redis</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>提供的能力</td>
          <td>队列、延迟投递</td>
          <td>队列、延迟投递</td>
          <td><span class="xd-good">队列、流、延迟投递</span></td>
          <td>队列、延迟投递</td>
        </tr>
        <tr>
          <td>跨实例</td>
          <td><span class="xd-bad">只在本进程</span></td>
          <td><span class="xd-good">是</span></td>
          <td><span class="xd-good">是</span></td>
          <td><span class="xd-good">是</span></td>
        </tr>
        <tr>
          <td>持久性</td>
          <td><span class="xd-bad">进程退出即丢</span></td>
          <td><span class="xd-good">持久队列，发布确认</span></td>
          <td><span class="xd-good">按保留期保存</span></td>
          <td><span class="xd-mid">取决于 AOF / RDB 与复制</span></td>
        </tr>
        <tr>
          <td>顺序</td>
          <td><span class="xd-mid">不承诺</span></td>
          <td><span class="xd-mid">不承诺，重试排到队尾</span></td>
          <td><span class="xd-good">同分区键有序</span></td>
          <td><span class="xd-mid">不承诺</span></td>
        </tr>
        <tr>
          <td>失败重试</td>
          <td>排回队尾</td>
          <td>重新发布到队尾</td>
          <td><span class="xd-mid">原位重试，同分区后面的消息等待</span></td>
          <td>原位重试</td>
        </tr>
        <tr>
          <td>死信</td>
          <td>每个主题一个有界列表</td>
          <td>死信队列</td>
          <td>死信主题</td>
          <td>死信流</td>
        </tr>
        <tr>
          <td>重放历史</td>
          <td><span class="xd-bad">无</span></td>
          <td><span class="xd-bad">无</span></td>
          <td><span class="xd-good">按时刻重放</span></td>
          <td><span class="xd-bad">无</span></td>
        </tr>
        <tr>
          <td>订阅方从未启动时发布的消息</td>
          <td>—</td>
          <td><span class="xd-bad">没有队列，丢弃</span></td>
          <td><span class="xd-good">留在主题里，首次订阅从最早位点读</span></td>
          <td><span class="xd-bad">没有流，丢弃</span></td>
        </tr>
        <tr>
          <td>消费与背压</td>
          <td>每个主题有界，排满时发布失败</td>
          <td>每个消费者预取 <code>PrefetchCount</code> 条</td>
          <td>组内同时干活的实例不超过分区数</td>
          <td>轮询取 <code>BatchSize</code> 条，流长度近似封顶</td>
        </tr>
        <tr>
          <td>Native AOT</td>
          <td><span class="xd-good">可用</span></td>
          <td><span class="xd-bad">不可用</span></td>
          <td><span class="xd-bad">不可用</span></td>
          <td><span class="xd-bad">不可用</span></td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
