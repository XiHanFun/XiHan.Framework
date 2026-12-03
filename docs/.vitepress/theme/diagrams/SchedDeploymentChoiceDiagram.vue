<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="三种部署组合在多实例下的差别：只换选举保证集群唯一的作业只跑一份，换数据库实现才有共享的运行时作业、历史与失联恢复" :min-width="820">
    <table class="xd-table">
      <thead>
        <tr>
          <th>维度</th>
          <th>InMemory</th>
          <th>InMemory + Kubernetes 选举</th>
          <th>Database</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>集群唯一的作业</td>
          <td><span class="xd-bad">每个实例各跑一份</span></td>
          <td><span class="xd-good">只在持有 Lease 的 Pod 上跑</span></td>
          <td><span class="xd-good">每条到期触发器只被一个节点抢到</span></td>
        </tr>
        <tr>
          <td>运行时登记的作业</td>
          <td><span class="xd-mid">只在本进程，重启即失</span></td>
          <td><span class="xd-mid">只在本进程，重启即失</span></td>
          <td><span class="xd-good">所有节点共享，持久</span></td>
        </tr>
        <tr>
          <td>运行历史</td>
          <td><span class="xd-mid">进程内，有条数上限</span></td>
          <td><span class="xd-mid">进程内，有条数上限</span></td>
          <td><span class="xd-good">集群共享，按天保留</span></td>
        </tr>
        <tr>
          <td>失联恢复、跨节点取消</td>
          <td><span class="xd-bad">无</span></td>
          <td><span class="xd-bad">无</span></td>
          <td><span class="xd-good">有</span></td>
        </tr>
        <tr>
          <td>重试</td>
          <td><span class="xd-mid">进程内的一次性触发器</span></td>
          <td><span class="xd-mid">进程内的一次性触发器</span></td>
          <td><span class="xd-good">存储里的一次性触发器，重启不丢</span></td>
        </tr>
        <tr>
          <td>要准备的基础设施</td>
          <td><span class="xd-good">无</span></td>
          <td><span class="xd-good">Lease 权限的 Role</span></td>
          <td><span class="xd-mid">五张表、唯一的节点 ID</span></td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
