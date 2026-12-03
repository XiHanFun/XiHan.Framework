import type { Component } from "vue";
import { defineXiHanTheme } from "@xihanfun/vitepress-theme";
import { defineAsyncComponent } from "vue";
import "./diagram.css";

// 正文里的图：diagrams/ 下每个 *Diagram.vue 以文件名全局注册，页面直接写 <XxxDiagram />；
// 按需加载，图只进用到它的页面的分包
const diagrams = import.meta.glob<Component>("./diagrams/*Diagram.vue", { import: "default" });

export default defineXiHanTheme({
  pageMarkdown: true,
  enhanceApp({ app }) {
    for (const [path, load] of Object.entries(diagrams)) {
      const name = path.slice(path.lastIndexOf("/") + 1, -".vue".length);
      app.component(name, defineAsyncComponent(load));
    }
  },
});
