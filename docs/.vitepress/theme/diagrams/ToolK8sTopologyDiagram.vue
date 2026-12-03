<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="xihan pack 生成的 Kustomize 产物部署后的拓扑：Service 只把流量送给就绪的 Pod，配置与绑定以只读卷挂入，Lease 保证集群唯一的作业只在一个 Pod 上运行，外部资源由托管服务提供" :min-width="920">
    <div class="xd-row is-top">
      <div class="xd-group">
        <span class="xd-group-label">命名空间（由 overlay 指定）</span>
        <div class="xd-col">
          <div class="xd-row">
            <div class="xd-box is-left">
              <span class="xd-title">Service &lt;name&gt;</span>
              <span class="xd-sub">ClusterIP · 端口 http、grpc</span>
              <span class="xd-sub">只含 readiness 通过的 Pod</span>
            </div>
            <span class="xd-arrow" />
            <div class="xd-group is-brand">
              <span class="xd-group-label">Deployment &lt;name&gt;</span>
              <div class="xd-row">
                <div class="xd-box is-brand is-left">
                  <span class="xd-title">Pod A · 容器 app</span>
                  <span class="xd-sub">/health/startup · ready · live</span>
                  <span class="xd-sub">持有 Lease：跑集群唯一作业</span>
                </div>
                <div class="xd-box is-left">
                  <span class="xd-title">Pod B · 容器 app</span>
                  <span class="xd-sub">/health/startup · ready · live</span>
                  <span class="xd-sub">候补：按轮询尝试接管</span>
                </div>
              </div>
            </div>
          </div>
          <div class="xd-grid" style="--xd-cols: 4">
            <div class="xd-box is-left">
              <span class="xd-title">ConfigMap &lt;name&gt;-config</span>
              <span class="xd-sub">挂到 /etc/xihan，轮询热更新</span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">Secret &lt;name&gt;-&lt;绑定名&gt;</span>
              <span class="xd-sub">挂到 /bindings/&lt;绑定名&gt;</span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">Lease · ServiceAccount · Role</span>
              <span class="xd-sub">get、update、patch 只限 leader.lease</span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">HPA · PDB</span>
              <span class="xd-sub">按 CPU 伸缩 · 至少留 1 个可用</span>
            </div>
          </div>
        </div>
      </div>
      <span class="xd-arrow is-long"><span class="xd-arrow-label">绑定里的连接串</span></span>
      <div class="xd-group">
        <span class="xd-group-label">集群外或其他命名空间</span>
        <div class="xd-col">
          <div class="xd-box is-muted">
            <span class="xd-title">数据库</span>
          </div>
          <div class="xd-box is-muted">
            <span class="xd-title">缓存 · 消息代理</span>
          </div>
          <div class="xd-box is-muted">
            <span class="xd-title">对象存储 · 配置中心</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
