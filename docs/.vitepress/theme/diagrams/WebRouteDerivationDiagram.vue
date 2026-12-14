<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="HTTP 路由由动词、请求是否带 id、是否有嵌套对象与契约是否只读决定；配置的覆盖与操作声明的 HttpRoute 优先，最后统一加前缀" :min-width="860">
    <div class="xd-col is-center">
      <div class="xd-box is-brand">
        <span class="xd-title">操作 ID <code>{resource}.{verb}</code></span>
        <span class="xd-sub">配置里有 <code>Routes:&lt;操作 ID&gt;</code>，或操作声明了 <code>HttpRoute</code> 时直接用它，跳过推导</span>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-row is-top">
        <div class="xd-col is-center branch">
          <span class="xd-tag is-brand">create</span>
          <span class="xd-arrow is-down" />
          <div class="xd-box route">
            <code>POST /{resource}</code>
            <span class="xd-sub">成功 201</span>
          </div>
        </div>
        <div class="xd-col is-center branch">
          <span class="xd-tag is-brand">update</span>
          <span class="xd-arrow is-down" />
          <div class="xd-box route">
            <code>PUT {target}</code>
            <span class="xd-sub">成功 200</span>
          </div>
        </div>
        <div class="xd-col is-center branch wide">
          <span class="xd-tag is-brand">get · list · delete</span>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-muted">请求有嵌套对象？</div>
          <div class="xd-row is-top">
            <div class="xd-col is-center">
              <span class="xd-arrow-label"><span>否</span><span class="xd-arrow is-down" /></span>
              <div class="xd-box route">
                <code>GET /{resource}</code>
                <span class="xd-sub">list</span>
                <code>GET {target}</code>
                <span class="xd-sub">get</span>
                <code>DELETE {target}</code>
                <span class="xd-sub">delete</span>
              </div>
            </div>
            <div class="xd-col is-center">
              <span class="xd-arrow-label"><span>是</span><span class="xd-arrow is-down" /></span>
              <div class="xd-box route">
                <code>POST /{resource}:list</code>
                <span class="xd-sub">list</span>
                <code>POST {target}:{verb}</code>
                <span class="xd-sub">get、delete</span>
              </div>
            </div>
          </div>
        </div>
        <div class="xd-col is-center branch wide">
          <span class="xd-tag is-brand">其他动词</span>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-muted">契约只读且没有嵌套对象？</div>
          <div class="xd-row is-top">
            <div class="xd-col is-center">
              <span class="xd-arrow-label"><span>是</span><span class="xd-arrow is-down" /></span>
              <div class="xd-box route"><code>GET {target}:{verb}</code></div>
            </div>
            <div class="xd-col is-center">
              <span class="xd-arrow-label"><span>否</span><span class="xd-arrow is-down" /></span>
              <div class="xd-box route"><code>POST {target}:{verb}</code></div>
            </div>
          </div>
        </div>
      </div>
      <div class="xd-row">
        <div class="xd-box is-left">
          <span class="xd-title"><code>{target}</code></span>
          <span class="xd-sub">请求有 <code>id</code> 属性：<code>/{resource}/{id}</code></span>
          <span class="xd-sub">没有：<code>/{resource}</code></span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box">
          <span class="xd-title">加 <code>RoutePrefix</code></span>
          <span class="xd-sub">推导与覆盖的结果都加</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box is-brand">
          <span class="xd-title">最终路由</span>
          <span class="xd-sub">两个操作撞路由则启动失败</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.branch {
  min-width: 150px;
}

.wide {
  min-width: 250px;
}

.route {
  gap: 2px;
  padding: 6px 10px;
}

.route code {
  font-size: 12px;
}
</style>
