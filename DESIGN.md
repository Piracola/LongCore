# LongCore 界面设计

## 双风扇仪表

浅色主题用纯白底，深色用中性深灰底。应用窗口、WebView 和启动遮罩的底色要一致。白色主题也保留仪表的石墨色面板，让读数在两种主题中都清晰可见。

标题栏保留窗口操作和最近活动。六个页面共用顶部导航，当前页面同时显示蓝色文字和下划线。性能模式按办公、游戏、狂飙排列，自定义功耗覆盖单独显示。固件回读和用户点选分开呈现，命令已接受但回读未确认时显示提醒。

概览左侧蓝色代表 CPU，右侧橙色代表 GPU，刻度、负载条和温度曲线保持一致。高温和过期用文字提示。散热模组是静态示意图，指针随温度变化，风扇转速取两路中的较高值。估算功耗需要两路有效负载。过期温度保留上次读数并注明状态，历史曲线在缺测时断开。

修改仪表时请注意，`ThermalPanel.vue` 的 SVG 刻度与 `cooling-module.webp` 共用 2172 × 724 坐标系。替换素材后要检查两侧轴心。硬件图不包含读数和文字，也不运行循环动画。图表下方保留完整的功能明细和还原入口。

## 颜色与排版

主题变量定义在 `JiaoLongControl/Client/src/assets/Global.scss`。启动底色还需同步 `Client/index.html` 和 `Server/Core/Utils/UiTheme.cs`。

| 变量 | 深色 | 浅色 |
|---|---|---|
| `--bg-app` | `#26282b` | `#ffffff` |
| `--bg-panel` | `#303236` | `#ffffff` |
| `--bg-raised` | `#3a3d42` | `#ffffff` |
| `--bg-inset` | `#222427` | `#f0f1f4` |
| `--ink` | `#f5f6f8` | `#15171d` |
| `--muted` | `#c2c6cf` | `#444954` |
| `--weak` | `#a7acb6` | `#626977` |
| `--accent` | `#8eb2ff` | `#133ed2` |
| `--action-blue` | `#2759df` | `#0e3bd8` |

交互控件使用主题蓝色。仪表大字使用 Segoe UI 粗体，实时读数使用等宽数字，避免数值变化时左右跳动。

### 温度语义（保留）

| 档 | 色 | 范围 |
|---|---|---|
| cool | `#60a5fa` | ≤70°C |
| warm | `#22d3ee` | 70–80°C |
| hot | `#fb923c` | 80–90°C |
| critical | `#f87171` | >90°C |

逻辑在 `utils/temperature.ts`（含滞回）。与 CSS `--temp-*` 同源。

### 分割与圆角

- 发丝线：`1px` `--hair` / `--hair-strong`  
- 圆角：`sm 4 / md 6 / lg 8`；pill 仅胶囊切换

### 动效

```
--dur-press 120ms
--dur-fast  150ms
--dur-base  200ms
--dur-slow  250ms  // 上限
```

- 读数（温/转/频/拖拽曲线）**瞬时**  
- 装饰动画 **零**（加载态除外）  
- 禁 `transition: all`

## 组件约定

### 控制模块三段式（Phase D）

1. **读数头**：标题 + 当前值（mono）+ 状态 badge  
2. **控件**：slider / switch / 分段  
3. **应用确认**：待应用 → 应用中 → 成功/失败（可回读）

### 按钮

- 主操作使用带对比文字的实心蓝色按钮
- 次操作：描边 / 低对比底  
- 危险：语义红描边或文字，二次确认  
- 禁紫渐变 CTA

### 图表

- 主题无霓虹  
- 面积低透明度  
- 网格弱化（`rgba(255,255,255,.05)`）  
- 实时曲线 `animation: false`

## 已拆除（不得回潮）

- `--color-accent-purple` 主色地位  
- `--glow-*` 与 body 多层 `radial-gradient`  
- `.glass-card` backdrop-blur  
- `.neon-*` / `cyber-*` 命名与视觉  
- 假 ECG、无限 spin/pulse 装饰  
- 紫渐变 apply 按钮

## 文件映射

| 关注点 | 路径 |
|---|---|
| CSS 令牌 | `Client/src/assets/Global.scss` |
| Tailwind 映射 / 基底 | `Client/src/style.css` |
| 壳 | `Client/src/pages/Main.vue` |
| 首页 | `Client/src/pages/Home.vue` |
| 温度逻辑 | `Client/src/utils/temperature.ts` |
| 动效遗产 | `../docs/07_动效原则.md`（**父仓**） |
| 决策与冻结表 | `docs/UI重构_最终方案_v4.md`（本仓，**现行**）<br>`../docs/09_UI全量重设计计划.md`（**父仓，已被取代**） |
