<script setup lang="ts">
import { ref, computed, onMounted, onUnmounted, type Ref, watch } from 'vue'
import { Message } from '@arco-design/web-vue'
import { Gauge, SlidersHorizontal, Microchip } from '@lucide/vue'
import HardwareHeader from '@/components/common/HardwareHeader.vue'
import gpuImage from '@/assets/gpu-module.webp'
import { FAN_MAX_RPM } from '@/constants'
import { NvidiaGpu } from '@/utils/bridge'
import { writeGate } from '@/domain/writeGate'
import { buildSparkline } from '@/utils/chart'
import { useConfigStore } from '@/stores/config'
import { useSystemInfoStore } from '@/stores/systemInfo'
import { storeToRefs } from 'pinia'
import { useCompositeWrite } from '@/composables/useCompositeWrite'
import CompositeSteps from '@/components/common/CompositeSteps.vue'
import ApplyBar from '@/components/common/ApplyBar.vue'
import PageShell from '@/components/common/PageShell.vue'
import { useActivityStore } from '@/stores/activity'

const configStore = useConfigStore()
const systemInfoStore = useSystemInfoStore()
const {
  gpuName,
  gpuDriverVersion,
  gpuDriverDate,
  gpuMemoryTotal,
  gpuBusWidth,
  gpuUtilization,
  gpuMemoryUtilization,
  gpuCoreClock,
  gpuMemoryClock,
  gpuTemp,
  gpuFanSpeed,
} = storeToRefs(systemInfoStore)
const loading = ref(false)
const composite = useCompositeWrite()
const activity = useActivityStore()
// 「还没读到」≠「读不到」。旧实现把首屏的 loading/error 一律判为缺失，
// 于是在第一次轮询回来之前会闪一张「未检测到独立 GPU」的错卡。
const gpuMissing = computed(
  () =>
    systemInfoStore.gpuStatic.state === 'error' ||
    systemInfoStore.gpuStatic.state === 'unavailable',
)
/** 首屏尚未尝试：显示等待，而不是下结论 */
const gpuPending = computed(
  () => systemInfoStore.gpuStatic.state === 'loading' && gpuName.value === null,
)

// --- Sparkline Chart History ---
const historyLength = 20
const utilHistory = ref<number[]>([])
const memUtilHistory = ref<number[]>([])
const coreClockHistory = ref<number[]>([])
const memClockHistory = ref<number[]>([])
const tempHistory = ref<number[]>([])
const fanSpeedHistory = ref<number[]>([])

const updateHistory = (history: Ref<number[]>, value: number | null, divisor = 1) => {
  if (value === null || !Number.isFinite(value)) return
  history.value.push(value / divisor)
  if (history.value.length > historyLength) {
    history.value.shift()
  }
}

let unwatch: (() => void) | null = null

onMounted(() => {
  updateHistory(utilHistory, gpuUtilization.value)
  updateHistory(memUtilHistory, gpuMemoryUtilization.value)
  updateHistory(coreClockHistory, gpuCoreClock.value, 100)
  updateHistory(memClockHistory, gpuMemoryClock.value, 100)
  updateHistory(tempHistory, gpuTemp.value)
  updateHistory(fanSpeedHistory, gpuFanSpeed.value, 100)

  const stopWatchers = [
    watch(gpuUtilization, (v) => updateHistory(utilHistory, v)),
    watch(gpuMemoryUtilization, (v) => updateHistory(memUtilHistory, v)),
    watch(gpuCoreClock, (v) => updateHistory(coreClockHistory, v, 100)),
    watch(gpuMemoryClock, (v) => updateHistory(memClockHistory, v, 100)),
    watch(gpuTemp, (v) => updateHistory(tempHistory, v)),
    watch(gpuFanSpeed, (v) => updateHistory(fanSpeedHistory, v, 100)),
  ]
  unwatch = () => stopWatchers.forEach((fn) => fn())
})

onUnmounted(() => {
  if (unwatch) unwatch()
})

// --- Chart Generation ---
function generateSvgPath(history: number[], yMax: number, smooth = true) {
  return buildSparkline(history, { width: 160, height: 40, max: yMax, smooth, area: true })
}

const utilChart = computed(() => generateSvgPath(utilHistory.value, 100))
const memUtilChart = computed(() => generateSvgPath(memUtilHistory.value, 100))
const coreClockChart = computed(() => generateSvgPath(coreClockHistory.value, 30)) // Corresponds to 3000 MHz
const memClockChart = computed(() => generateSvgPath(memClockHistory.value, 100)) // Corresponds to 10000 MHz
const tempChart = computed(() => generateSvgPath(tempHistory.value, 100))
const fanChart = computed(() => generateSvgPath(fanSpeedHistory.value, FAN_MAX_RPM / 100))
const charts = computed(() => [
  { label: '核心频率', value: gpuCoreClock.value, unit: 'MHz', chart: coreClockChart.value },
  { label: '显存频率', value: gpuMemoryClock.value, unit: 'MHz', chart: memClockChart.value },
  { label: 'GPU 负载', value: gpuUtilization.value, unit: '%', chart: utilChart.value },
  { label: '显存负载', value: gpuMemoryUtilization.value, unit: '%', chart: memUtilChart.value },
  { label: 'GPU 温度', value: gpuTemp.value, unit: '°C', chart: tempChart.value },
  {
    label: 'GPU 风扇',
    value: gpuFanSpeed.value,
    unit: 'RPM',
    chart: fanChart.value,
    stale: systemInfoStore.fanSpeed.state === 'stale',
  },
])
const gpuStale = computed(() => systemInfoStore.gpuDynamic.state === 'stale')

// --- Settings and Presets Logic ---
const GPUData = computed(() => configStore.config?.Gpu)

// 改参数即存盘（只落 config.yaml，不碰硬件）：避免"调完滑条没点应用，重启就没了"。
// 真正的下发只在「应用」里发生（LockGpuClock / LockMemoryClock）。
//
// 关键守卫：本页进入时会按驱动值域**钳制** GpuClock / MemoryClock / PowerLimit，
// 若不加区分，用户只是浏览页面也会触发 debouncedSave，把他从没动过的值写回配置。
// 因此只有「用户自己改过」或「明确要求落盘」时才存盘。
const userTouched = ref(false)
const clampOnly = ref(false)

watch(
  () => JSON.stringify(GPUData.value),
  () => {
    if (!composite.isBusy.value) composite.reset()
    if (clampOnly.value) return
    if (!userTouched.value) return
    configStore.debouncedSave()
  },
)

const coreClockRange = ref({ Min: 0, Max: 500 })
const memClockRange = ref({ Min: 0, Max: 1500 })
// 功耗限制滑条本身已被注释掉，但「重置」仍要把 PowerLimit 拉回驱动上限
// （handleResetNormal），故值域与钳制都要留着。
const powerLimitRange = ref({ Min: 50, Max: 140 })

async function fetchGpuRanges() {
  // 钳制期：本函数会把越界的配置值拉回值域内，这属于「按驱动能力修正」，
  // 不是用户意图，因此期间禁止自动落盘。
  clampOnly.value = true
  try {
    // 只读活着的滑条需要的三个值域。高级超频面板已整段删除，其偏移/温度墙/能力探测
    // 的 NVAPI 调用一并撤销 —— 那套探测会在用户 V/F 曲线上真的写值，冷启动不该做。
    const [core, mem, power] = await Promise.all([
      NvidiaGpu.GetGpuCoreClockRange(),
      NvidiaGpu.GetGpuMemoryClockRange(),
      NvidiaGpu.GetGpuPowerLimitRange(),
    ])

    if (core.Success && core.Data) {
      const min = core.Data.Min ?? 0
      const max = core.Data.Max ?? 500
      coreClockRange.value = { Min: min, Max: max }
      if (GPUData.value && (GPUData.value.GpuClock < min || GPUData.value.GpuClock > max)) {
        GPUData.value.GpuClock = max
      }
    }

    if (mem.Success && mem.Data) {
      const min = mem.Data.Min ?? 0
      const max = mem.Data.Max ?? 1500
      memClockRange.value = { Min: min, Max: max }
      if (GPUData.value && (GPUData.value.MemoryClock < min || GPUData.value.MemoryClock > max)) {
        GPUData.value.MemoryClock = max
      }
    }

    if (power.Success && power.Data) {
      const min = power.Data.Min ?? 50
      const max = power.Data.Max ?? 140
      powerLimitRange.value = { Min: min, Max: max }
      if (GPUData.value && (GPUData.value.PowerLimit < min || GPUData.value.PowerLimit > max)) {
        GPUData.value.PowerLimit = max
      }
    }
  } catch (err) {
    console.error('Failed to fetch GPU ranges', err)
  } finally {
    clampOnly.value = false
  }
}
/**
 * 基准快照的捕获时机：`fetchGpuRanges()` 会按驱动值域钳制 GpuClock/MemoryClock，
 * 基准必须取「钳制之后」的值，否则用户什么都没动也会看到「待应用 N 项」。
 * 配置改为后台加载后，setup 期 GPUData 可能还是 null —— 故在配置到位、
 * 且（首次进入时）钳制完成后统一落一次。
 */
const appliedSnapshot = ref<string | null>(null)
function captureBaseline() {
  if (appliedSnapshot.value !== null) return
  appliedSnapshot.value = JSON.stringify([
    GPUData.value?.GpuClock ?? null,
    GPUData.value?.MemoryClock ?? null,
  ])
}
const gpuPendingCount = computed(() => {
  if (!GPUData.value || appliedSnapshot.value === null) return 0
  const [clock, memory] = JSON.parse(appliedSnapshot.value) as [number | null, number | null]
  return Number(GPUData.value.GpuClock !== clock) + Number(GPUData.value.MemoryClock !== memory)
})
const applyPhase = computed(() => {
  if (composite.state.value.phase !== 'idle') return composite.state.value.phase
  return gpuPendingCount.value > 0 ? ('pending' as const) : ('idle' as const)
})
const applyStatus = computed(() => {
  if (applyPhase.value === 'pending') return `${gpuPendingCount.value} 项待应用`
  if (applyPhase.value === 'running') return '正在应用 GPU 设置…'
  if (applyPhase.value === 'partial') return '部分设置未应用，已应用的设置会保留'
  if (applyPhase.value === 'failed') return composite.state.value.message || '应用失败'
  if (applyPhase.value === 'success') return '命令已接受，实际频率见实时读数'
  // 从未成功应用过：不能声称"已存盘"（照 CPU 页的 neverApplied 语义）。
  // appliedSnapshot 为 null 有两种成因：尚未落基准（后台探测未完成），或用户在探测期间
  // 动过滑条而我们刻意没落基准（见 IIFE 里的 userTouched 守卫）—— 两种都得说"未应用"。
  return '设置自动保存，应用后锁定频率'
})

// 顶部 async setup 是「切到 GPU 偶发卡顿」的根因：顶层 await 会让本页变成异步组件，
// RightSide 的 <Suspense> 必须等它全部 resolve 才渲染 —— 其中 fetchGpuRanges() 要等 3 个
// NVAPI 值域调用在宿主往返，值域探测期间整页只剩加载圈。改成后台补齐：首屏立即出，
// 值域到位后滑条自行撑开。
void (async () => {
  try {
    if (!configStore.config) await configStore.fetchConfig()
    await fetchGpuRanges()
    // 用户在值域探测往返期间已经动过滑条 → 此时取基准等于把「尚未下发的意图」
    // 当成已应用基准，状态条会说"无待应用"而值其实从未写进硬件。宁可不落基准。
    if (userTouched.value) return
    // 必须在钳制之后取基准，否则首次进入会凭空显示「待应用 2 项」
    captureBaseline()
  } catch (err) {
    console.error('GPU 初始化失败', err)
  }
})()

async function handleApplyNormal() {
  // 前端一致性闸门：NVAPI 侧另有校验，但越界值不该等到驱动才被拒
  const clockGate = writeGate.gpu(GPUData.value!.GpuClock, {
    min: coreClockRange.value.Min,
    max: coreClockRange.value.Max,
  })
  const memGate = writeGate.gpu(GPUData.value!.MemoryClock, {
    min: memClockRange.value.Min,
    max: memClockRange.value.Max,
  })
  if (!clockGate.allowed || !memGate.allowed) {
    Message.error((!clockGate.allowed ? clockGate.reason : memGate.reason) || '值超出允许范围')
    return
  }
  // 用户明确点了应用：此后允许把当前值落盘
  userTouched.value = true
  if (!GPUData.value) return
  loading.value = true
  const gpuClock = GPUData.value.GpuClock
  const memClock = GPUData.value.MemoryClock
  const event = await composite.run({
    source: 'user',
    transport: 'nvapi',
    requestedValue: `${gpuClock}/${memClock} MHz`,
    reversible: 'b',
    compensation: '如需改回，请重新设定频率后再次应用',
    preRead: null,
    steps: [
      {
        label: `锁定核心 ${gpuClock} MHz`,
        transport: 'nvapi',
        requestedValue: gpuClock,
        run: () => NvidiaGpu.LockGpuClock(gpuClock),
      },
      {
        label: `锁定显存 ${memClock} MHz`,
        transport: 'nvapi',
        requestedValue: memClock,
        run: () => NvidiaGpu.LockMemoryClock(memClock),
      },
      {
        label: '保存配置',
        transport: 'config',
        requestedValue: 'save',
        run: async () => {
          const res = await configStore.saveConfig()
          return { accepted: !!res?.Success, message: res?.Message }
        },
      },
    ],
  })
  const { ok, failed } = composite.summary.value
  if (event.partialApplied) {
    Message.warning(`已接受 ${ok} 项命令，其余操作未完成。`)
  } else if (failed) {
    Message.error(composite.state.value.message || '应用失败')
  } else {
    Message.success('锁频命令已接受，设置已保存')
    appliedSnapshot.value = JSON.stringify([gpuClock, memClock])
  }
  activity.record({
    source: 'user',
    intent: `GPU 锁频 ${gpuClock}/${memClock} MHz`,
    requestedValue: `${gpuClock}/${memClock}`,
    outcome: event.partialApplied ? 'partial' : failed ? 'failed' : 'applied',
    reversible: 'b',
  })
  loading.value = false
}

async function handleResetNormal() {
  loading.value = true
  try {
    const clockRes = await NvidiaGpu.ResetGpuClock()
    if (!clockRes.Success) {
      Message.error(clockRes.Message || 'GPU 频率重置失败')
      return
    }
    const memClockRes = await NvidiaGpu.ResetMemoryClock()
    if (!memClockRes.Success) {
      Message.error(memClockRes.Message || '显存频率重置失败')
      return
    }
    if (GPUData.value) {
      GPUData.value.GpuClock = coreClockRange.value.Max
      GPUData.value.MemoryClock = memClockRange.value.Max
      GPUData.value.PowerLimit = powerLimitRange.value.Max
    }
    const saveRes = await configStore.saveConfig()
    if (saveRes?.Success) {
      Message.info('已发送解除锁频命令，设置已保存')
    } else {
      Message.error(saveRes?.Message || '重置值保存失败')
    }
  } catch {
    Message.error('未能解除锁频，请检查显卡驱动')
  } finally {
    loading.value = false
  }
}
</script>

<template>
  <PageShell title="GPU 设置" hide-title>
    <HardwareHeader
      :image="gpuImage"
      :title="gpuName || 'GPU 设置'"
      :detail="
        gpuPending
          ? '正在读取显卡信息…'
          : gpuMissing
            ? '独立显卡不可用'
            : systemInfoStore.gpuStatic.state === 'stale'
              ? '显卡信息已过期'
              : '独立显卡'
      "
      :metrics="[
        { label: '核心频率', value: gpuCoreClock, unit: 'MHz', stale: gpuStale },
        { label: '显存频率', value: gpuMemoryClock, unit: 'MHz', stale: gpuStale },
        { label: 'GPU 负载', value: gpuUtilization, unit: '%', stale: gpuStale },
        { label: 'GPU 温度', value: gpuTemp, unit: '°C', stale: gpuStale },
      ]"
    />
    <div v-if="gpuMissing && !gpuName" class="panel-card control-panel">
      <h2 class="section-label">无法读取独立显卡</h2>
      <p class="control-note">
        请检查显卡驱动和系统设置中的独显直连选项。更改输出模式后需要重启电脑。
      </p>
    </div>
    <div v-else-if="GPUData && gpuName && !gpuPending" class="control-grid">
      <section class="panel-card control-panel">
        <h2 class="section-label"><SlidersHorizontal />锁定频率</h2>
        <div class="control-fields">
          <div class="space-y-2">
            <div class="field-label">
              <span>核心频率</span><span>{{ GPUData.GpuClock }} MHz</span>
            </div>
            <a-slider
              v-model="GPUData.GpuClock"
              aria-label="核心频率"
              :disabled="loading"
              :min="coreClockRange.Min"
              :max="coreClockRange.Max"
              class="w-full"
              @change="userTouched = true"
            />
          </div>
          <div class="space-y-2">
            <div class="field-label">
              <span>显存频率</span><span>{{ GPUData.MemoryClock }} MHz</span>
            </div>
            <a-slider
              v-model="GPUData.MemoryClock"
              aria-label="显存频率"
              :disabled="loading"
              :min="memClockRange.Min"
              :max="memClockRange.Max"
              class="w-full"
              @change="userTouched = true"
            />
          </div>
        </div>
        <ApplyBar
          :phase="applyPhase"
          :status-text="applyStatus"
          :busy="loading"
          apply-label="应用 GPU 设置"
          reset-label="解除锁频"
          @reset="handleResetNormal"
          @apply="handleApplyNormal"
        />
        <CompositeSteps
          :steps="composite.state.value.steps"
          :partial="composite.state.value.partialApplied"
          :message="composite.state.value.message"
        />
      </section>
      <section class="panel-card control-panel">
        <h2 class="section-label"><Microchip />显卡信息</h2>
        <dl class="data-rows">
          <div>
            <dt>驱动版本</dt>
            <dd>{{ gpuDriverVersion ?? '—' }}</dd>
          </div>
          <div>
            <dt>驱动日期</dt>
            <dd>{{ gpuDriverDate ?? '—' }}</dd>
          </div>
          <div>
            <dt>显存容量</dt>
            <dd>{{ gpuMemoryTotal ?? '—' }}</dd>
          </div>
          <div>
            <dt>总线宽度</dt>
            <dd>{{ gpuBusWidth ?? '—' }}</dd>
          </div>
        </dl>
      </section>
    </div>
    <div v-else class="flex items-center justify-center p-5"><a-spin dot /></div>
    <section v-if="gpuName" class="panel-card control-panel">
      <h2 class="section-label">
        <Gauge />实时读数<span v-if="gpuStale" class="control-note">显卡读数过期</span>
      </h2>
      <div class="gpu-trends">
        <div v-for="item in charts" :key="item.label">
          <span>{{ item.label }}{{ item.stale ? ' · 读数过期' : '' }}</span>
          <strong
            >{{ item.value ?? '—' }} <small>{{ item.unit }}</small></strong
          >
          <svg viewBox="0 0 160 40" preserveAspectRatio="none" aria-hidden="true">
            <path :d="item.chart.area" fill="currentColor" opacity=".09" />
            <path :d="item.chart.line" fill="none" stroke="currentColor" stroke-width="2" />
          </svg>
        </div>
      </div>
    </section>
  </PageShell>
</template>
<style scoped lang="scss">
.gpu-trends {
  display: grid;
  grid-template-columns: repeat(6, minmax(0, 1fr));
  gap: 16px;
  > div {
    display: grid;
    gap: 5px;
    min-width: 0;
  }
  span {
    color: var(--muted);
    font-size: 14px;
  }
  strong {
    font-size: 22px;
    font-variant-numeric: tabular-nums;
  }
  small {
    font-size: 14px;
  }
  svg {
    width: 100%;
    height: 44px;
    color: var(--temp-hot);
  }
  @media (max-width: 960px) {
    grid-template-columns: repeat(3, minmax(0, 1fr));
  }
}
</style>
