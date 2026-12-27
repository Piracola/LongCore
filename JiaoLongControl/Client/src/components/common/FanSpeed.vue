<script setup lang="ts">
/**
 * 转速与温度记录（风扇曲线页底部卡）。
 *
 * 纯渲染：采样与历史都在 stores/telemetry.ts（App.vue 全局挂载、切页不停），
 * 本组件不再持有定时器 —— 旧实现 onUnmounted 即丢历史，切页回来图表只剩一段。
 * 图表用统一 TrendChart（活值图例 + 无轴线仪表风）：左轴 RPM / 右轴 °C
 * 双轴混排，null 断线不补 0。
 */
import { chartTheme } from '@/theme/theme'
import { computed } from 'vue'
import TrendChart from '@/components/common/TrendChart.vue'
import { useTelemetryStore } from '@/stores/telemetry'
import { FAN_MAX_RPM, POLL_INTERVAL_FAN_SPEED } from '@/constants'
import type { TrendSeries } from '@/utils/chart'

const telemetry = useTelemetryStore()

// 转速与概览两路表盘同色。

const series = computed<TrendSeries[]>(() => [
  {
    key: 'cpuFan',
    label: 'CPU 转速',
    color: chartTheme.value.cpu,
    unit: 'RPM',
    axis: 'left',
    axisMax: FAN_MAX_RPM,
    data: telemetry.samples.map((s) => s.cpuFan),
  },
  {
    key: 'gpuFan',
    label: 'GPU 转速',
    color: chartTheme.value.gpu,
    unit: 'RPM',
    axis: 'left',
    axisMax: FAN_MAX_RPM,
    data: telemetry.samples.map((s) => s.gpuFan),
  },
  {
    key: 'cpuTemp',
    label: 'CPU 温度',
    color: '#0d9488',
    unit: '°C',
    axis: 'right',
    axisMax: 100,
    data: telemetry.samples.map((s) => s.cpuTemp),
  },
  {
    key: 'gpuTemp',
    label: 'GPU 温度',
    color: '#db516f',
    unit: '°C',
    axis: 'right',
    axisMax: 100,
    data: telemetry.samples.map((s) => s.gpuTemp),
  },
])

const times = computed(() => telemetry.times)
</script>

<template>
  <div class="fan-speed-root panel-card p-5 space-y-3">
    <div class="flex justify-between items-center select-none">
      <h2 class="section-label head-title">转速与温度记录</h2>
      <span class="text-[13px] text-weak tnum">
        {{ POLL_INTERVAL_FAN_SPEED / 1000 }} 秒采样 · {{ telemetry.stateLabel }}
      </span>
    </div>
    <TrendChart :series="series" :times="times" :height="240" empty-text="正在等待读数…" />
  </div>
</template>

<style scoped>
/* section-label 全局样式带 16px 下边距，卡内标题行需要与右侧状态同行对齐 */
.head-title {
  margin: 0;
}

.fan-speed-root {
  min-width: 0;
  max-width: 100%;
}
</style>
