<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="xihan pack 只读一份应用清单与它引用的文件，写出四组产物；带条件的文件只在清单写了对应字段时生成" :min-width="900">
    <div class="xd-row">
      <div class="xd-col">
        <div class="xd-box is-brand is-left">
          <span class="xd-title">xihan.app.json</span>
          <span class="xd-sub">名字、镜像、端口、绑定、配置、</span>
          <span class="xd-sub">探针、停机、副本、Lease</span>
        </div>
        <div class="xd-box is-muted is-left">
          <span class="xd-title">清单引用的文件</span>
          <span class="xd-sub">project · build.context · config.files</span>
        </div>
      </div>
      <span class="xd-arrow"><span class="xd-arrow-label">xihan pack</span></span>
      <div class="xd-grid" style="--xd-cols: 2">
        <div class="xd-group">
          <span class="xd-group-label">dockerfile → docker build</span>
          <div class="xd-box is-left">
            <span class="xd-title">Dockerfile</span>
            <span class="xd-sub">多阶段构建，chiseled 运行镜像，非 root</span>
            <span class="xd-title">Dockerfile.dockerignore</span>
            <span class="xd-sub">bin/ obj/ deploy/ .git/</span>
          </div>
        </div>
        <div class="xd-group">
          <span class="xd-group-label">kustomize → kubectl apply -k</span>
          <div class="xd-box is-left">
            <span class="xd-title">deployment.yaml · service.yaml · kustomization.yaml</span>
            <span class="xd-sub">configmap.yaml：有 config.files</span>
            <span class="xd-sub">hpa.yaml：有 scaling</span>
            <span class="xd-sub">pdb.yaml：副本数大于 1</span>
            <span class="xd-sub">rbac.yaml：有 leader</span>
            <span class="xd-sub">bindings.example.yaml：有 bindings，样板，不进 kustomization</span>
          </div>
        </div>
        <div class="xd-group">
          <span class="xd-group-label">compose → docker compose up</span>
          <div class="xd-box is-left">
            <span class="xd-title">compose.yaml</span>
            <span class="xd-sub">应用服务 + 每个绑定一个依赖服务</span>
          </div>
        </div>
        <div class="xd-group">
          <span class="xd-group-label">aspire → AppHost 项目</span>
          <div class="xd-box is-left">
            <span class="xd-title">aspire/XiHanAppHost.g.cs</span>
            <span class="xd-sub">Add&lt;名字&gt;() 扩展方法，登记应用与绑定资源</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
