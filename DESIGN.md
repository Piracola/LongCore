---
version: alpha
name: LongCore
description: 蛟龙笔记本硬件控制中心的界面与交互规范
colors:
  bg-app: "#26282b"
  bg-panel: "#303236"
  bg-raised: "#3a3d42"
  bg-inset: "#222427"
  ink: "#f5f6f8"
  muted: "#c2c6cf"
  weak: "#a7acb6"
  accent: "#8eb2ff"
  action-blue: "#2759df"
  primary: "{colors.action-blue}"
  temp-cool: "#60a5fa"
  temp-warm: "#22d3ee"
  temp-hot: "#fb923c"
  temp-critical: "#f87171"
typography:
  ui:
    fontFamily: Segoe UI Variable Text
  mono:
    fontFamily: JetBrains Mono
  xs:
    fontSize: 12px
  sm:
    fontSize: 13px
  base:
    fontSize: 14px
  lg:
    fontSize: 16px
  xl:
    fontSize: 18px
  2xl:
    fontSize: 22px
  3xl:
    fontSize: 28px
rounded:
  sm: 4px
  md: 6px
  lg: 8px
  pill: 999px
spacing:
  panel-gap: 16px
  panel-padding: 20px
motion:
  press:
    duration: 120ms
  fast:
    duration: 150ms
  base:
    duration: 200ms
  slow:
    duration: 250ms
---

## Overview

LongCore 用于查看蛟龙笔记本的硬件状态、调整散热和功耗。石墨色仪表和金属硬件插图标明正在操作的部件。读数、设置和操作结果分区呈现，方便用户核对参数有没有生效。

## Colors

蓝色标识 CPU，橙色标识 GPU。仪表、负载条、曲线和图例共用这一对应关系。温度提示从蓝、青、橙到红，分级与滞回由 [温度工具](JiaoLongControl/Client/src/utils/temperature.ts) 统一处理。高温、过期和错误同时写明状态。

主操作用实心蓝底和高对比文字，次操作用描边。危险操作用红色文字或描边，确认前列出具体后果。选中态同时改变文字和下划线或背景，键盘焦点独立可见。

## Themes

浅色用白底，深色用中性深灰底。石墨色仪表和页头在两种主题下都保留。跟随系统时，窗口、启动遮罩、页面、弹窗和图表同步切换。修改底色时同步检查 [主题样式](JiaoLongControl/Client/src/assets/Global.scss)、[启动页](JiaoLongControl/Client/index.html) 和 [窗口底色](JiaoLongControl/Server/Core/Utils/UiTheme.cs)。

| 颜色 | 深灰 | 白色 |
|---|---|---|
| bg-app | #26282b | #ffffff |
| bg-panel | #303236 | #ffffff |
| bg-raised | #3a3d42 | #ffffff |
| bg-inset | #222427 | #f0f1f4 |
| ink | #f5f6f8 | #15171d |
| muted | #c2c6cf | #444954 |
| weak | #a7acb6 | #626977 |
| accent | #8eb2ff | #133ed2 |
| action-blue | #2759df | #0e3bd8 |
| primary | 同 action-blue | 同 action-blue |
| temp-cool | #60a5fa | #2563eb |
| temp-warm | #22d3ee | #0891b2 |
| temp-hot | #fb923c | #b54708 |
| temp-critical | #f87171 | #dc2626 |

## Typography

页面标题和仪表主值用粗体。实时数字用等宽数字，单位紧跟数值并降低视觉权重。用完整名称说明对象，例如「CPU 风扇」「GPU 温度」「封装功耗估算」。长硬件名允许换行，优先留足读数和操作空间。

## Layout

标题栏保留应用标识、最近活动和窗口按钮。一级页面共用顶部导航。新页面从 [PageShell](JiaoLongControl/Client/src/components/common/PageShell.vue) 开始，保留可供读屏定位的主标题。先展示读数和当前状态，再按任务组织控件，提交和反馈放在对应的控件组内。

控制页复用 [HardwareHeader](JiaoLongControl/Client/src/components/common/HardwareHeader.vue)，左侧是对应部件的静态插图和名称，右侧是关键读数或状态。宽度不足时让控制区换行或堆叠，保持从上到下的操作顺序。系统设置按任务分类，切换分类保留编辑状态。

## Elevation & Depth

金属质感、螺丝和内描边集中在仪表与硬件页头。操作区使用实色面板、细边框和弱分隔线。图表弱化网格，面积用低透明度填充。需要核对的项目只在对应行强调。

## Shapes

小圆角用于控件，中等圆角用于按钮，较大圆角用于面板。胶囊形仅用于切换控件。应用、托盘和安装器共用蓝底银白 LC 图标，标题栏使用同源图像。替换后检查托盘尺寸下的字母轮廓和透明边缘。

## Components

### 概览与仪表

[双风扇仪表](JiaoLongControl/Client/src/components/common/ThermalPanel.vue) 左右圆环分别展示 CPU 和 GPU 风扇转速。各自取风扇通道的 RPM，指针上限取共享转速常量。越界只截断图形，保留原始数值。温度分列在中央，功耗估算放在性能模式行。两路负载齐全才估算，旧读数参与计算时标记过期。

散热模组原图与仪表共用坐标系，换图要对齐两侧轴心。图中不烘焙文字和读数。插图按当前页面加载，图表和明细表进入可视范围时再创建。概览的状态摘要和明细共用一次回读。

### 控件与反馈

| 场景 | 交互和文案 |
|---|---|
| 性能模式 | 按办公、游戏、狂飙排列。自定义功耗单列，用户选择、固件回读和命令结果分别显示。切档后同步明细和还原范围。 |
| 参数调整 | 使用 [ApplyBar](JiaoLongControl/Client/src/components/common/ApplyBar.vue)。调整后给出待应用状态，执行时防止重复提交。重置表单、保存设置和应用到硬件分别命名。 |
| 开关 | 设置行写清功能、影响和生效时间。尚未读到状态时显示读取提示。支持回读的硬件开关按实测显示，需要重启的开关说明当前显示的是请求值。 |
| 风扇曲线 | 支持拖动和键盘输入数值。展示保存进度，切页保留最后一次编辑。恢复默认只影响曲线，交还 EC 温控另行确认并列出连带影响。 |
| [功能明细与还原](JiaoLongControl/Client/src/components/common/AppliedFeaturesBoard.vue) | 设置值和实测值分列，技术详情按需展开。筛选只影响显示。单项和批量还原前都要说明影响范围，批量还原同时说明跳过的项目。 |

### 状态与措辞

按钮用动词和对象，如「编辑风扇曲线」「重新读取」。提示先写发生了什么，再给下一步。只收到命令确认时用「已接受，生效未确认」。部分完成时指出失败步骤和已保留的设置。已保存的偏好、实测结果和下次启动行为分别描述。

缺测用「—」，真实零值保留。读取失败但有旧值时保留上次读数并标记过期，历史曲线在缺测处断开。「无法读取」表示设备不提供读数，「读取失败」表示本次查询没有取得结果，「设置与实测不一致」表示两个值都已取得。

## Do's and Don'ts

提交前在白色、深灰和跟随系统下检查首屏及滚动区域。缩到最小窗口，检查页头、表格和操作条。用键盘完成导航、编辑和取消确认。用模拟桥接覆盖正常、真零、缺测、过期、写入被拒和命令已接受但未确认。快速切页并检查是否重复加载配图、重复查询或丢失编辑。

实时读数和拖动即时更新，动效只用于交互反馈与加载。禁用全属性过渡、装饰性循环动画、假波形、紫色渐变主按钮、霓虹光晕、背景模糊和多层径向渐变。不要把缺测显示为零、关闭或已生效。
