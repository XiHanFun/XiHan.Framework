<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="四个消息 Provider 的取舍：单进程用内存代理，多实例工作队列用 RabbitMQ 或 Redis，要同键有序与重放用 Kafka" :min-width="860">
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
          <td>能力</td>
          <td>queue、delayed</td>
          <td>queue、delayed</td>
          <td><span class="xd-good">queue、stream、delayed</span></td>
          <td>queue、delayed</td>
        </tr>
        <tr>
          <td>跨实例</td>
          <td><span class="xd-bad">只在本进程</span></td>
          <td><span class="xd-good">竞争与广播</span></td>
          <td><span class="xd-good">竞争与广播</span></td>
          <td><span class="xd-good">竞争与广播</span></td>
        </tr>
        <tr>
          <td>持久性</td>
          <td><span class="xd-bad">进程退出即丢</span></td>
          <td><span class="xd-good">持久队列 · 发布确认</span></td>
          <td><span class="xd-good">acks=all · 幂等生产者</span></td>
          <td><span class="xd-mid">取决于 AOF / RDB，不等副本</span></td>
        </tr>
        <tr>
          <td>顺序</td>
          <td><span class="xd-mid">入队顺序，重试排到队尾</span></td>
          <td><span class="xd-mid">不承诺，重试排到队尾</span></td>
          <td><span class="xd-good">同键有序，原位重试</span></td>
          <td><span class="xd-mid">组内轮流分发，原位重试</span></td>
        </tr>
        <tr>
          <td>按时刻重放</td>
          <td><span class="xd-bad">无</span></td>
          <td><span class="xd-bad">无</span></td>
          <td><span class="xd-good">IMessageReplayer</span></td>
          <td><span class="xd-bad">无</span></td>
        </tr>
        <tr>
          <td>延迟投递</td>
          <td><span class="xd-mid">最小堆，不持久</span></td>
          <td><span class="xd-good">TTL 档位队列</span></td>
          <td><span class="xd-good">档位延迟主题</span></td>
          <td><span class="xd-good">有序集合，服务端时间</span></td>
        </tr>
        <tr>
          <td>死信</td>
          <td>每主题有界列表</td>
          <td>死信队列</td>
          <td>死信主题</td>
          <td>死信流</td>
        </tr>
        <tr>
          <td>没有订阅者时发布</td>
          <td>丢弃</td>
          <td>丢弃（订阅方声明队列）</td>
          <td>写进主题，按保留期清理</td>
          <td>丢弃（订阅方建流）</td>
        </tr>
        <tr>
          <td>运维要点</td>
          <td><span class="xd-good">零配置</span></td>
          <td>队列深度、死信队列</td>
          <td><span class="xd-mid">规划分区，关了自动建主题要预建</span></td>
          <td><span class="xd-mid">轮询消费、MaxLength 裁剪、禁用 allkeys-* 淘汰</span></td>
        </tr>
        <tr>
          <td>Native AOT</td>
          <td><span class="xd-good">兼容</span></td>
          <td><span class="xd-bad">不兼容</span></td>
          <td><span class="xd-bad">不兼容</span></td>
          <td><span class="xd-bad">不兼容</span></td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
