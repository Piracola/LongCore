<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, useTemplateRef } from 'vue'
import { Message } from '@arco-design/web-vue'
import { ChevronDown, ChevronRight, Cpu, Fan, Power, SlidersHorizontal, Zap } from '@lucide/vue'
import { storeToRefs } from 'pinia'
import TrendChart from '@/components/common/TrendChart.vue'
import ThermalPanel from '@/components/common/ThermalPanel.vue'
import PageShell from '@/components/common/PageShell.vue'
import AppliedFeaturesBoard from '@/components/common/AppliedFeaturesBoard.vue'
import useStore, { preloadPage } from '@/stores'
import { useModeStore, type ModeSelection } from '@/stores/mode'
import { FIRMWARE_MODE_LABELS, type FirmwareMode } from '@/domain/modes'
import { useSystemInfoStore } from '@/stores/systemInfo'
import { useFanStore } from '@/stores/fan'
import { tempLevel } from '@/utils/temperature'
import type { TrendSeries } from '@/utils/chart'
import { TEMP_HISTORY_INTERVAL_MS } from '@/constants'
import { chartTheme } from '@/theme/theme'

const systemInfoStore = useSystemInfoStore()
const modeStore = useModeStore()
const fanStore = useFanStore()
const pageStore = useStore()
const modeOptions: FirmwareMode[] = ['quiet', 'balance', 'performance']

const features = useTemplateRef('features')
const details = useTemplateRef('details')
const detailsButton = useTemplateRef('detailsButton')
function returnToTop() {
  detailsButton.value?.closest('.page-shell')?.scrollTo({ top: 0 })
  detailsButton.value?.focus({ preventScroll: true })
}
function showDetails() {
  details.value?.focus({ preventScroll: true })
  details.value?.scrollIntoView({ block: 'start' })
}

// 两路负载都可用时才估算总功耗。该值不参与控制。
const packagePower = computed(() => {
  const { cpuUsageValue: cpu, gpuUtilization: gpu } = systemInfoStore
  if (cpu === null || gpu === null) return null
  return Math.round((cpu * 45 + gpu * 80) / 100)
})
const powerStale = computed(
  () => systemInfoStore.cpuUsage.state === 'stale' || systemInfoStore.gpuDynamic.state === 'stale',
)

const fanStatus = computed(() => {
  const service = fanStore.curveService
  if (service.state === 'loading') return '读取中'
  if (service.value === null) return '未确认'
  const name = service.value ? '应用内曲线' : 'EC 自动温控'
  return service.state === 'stale' ? name + ' · 过期' : name
})

function isModeActive(kind: 'preset' | 'custom', mode?: FirmwareMode): boolean | 'pending' {
  // 激活态只认 store 的 activeKind（此前这里另有一套 selected 判定 —— 两套口径迟早跑偏）。
  // 'none' = 冷启动且尚未对齐观察值；!selected 兜底是因为 followFirmware 在还没读到档位时
  // 会把 syncing 置真但不设 selected，此时 activeKind 为 'pending'，直接解引用会崩。
  const active = modeStore.activeKind
  if (active === 'none' || !modeStore.selected) return false
  if (kind === 'custom') {
    if (modeStore.selected.kind !== 'custom') return false
    return active === 'custom' ? true : 'pending'
  }
  if (modeStore.selected.kind !== 'preset') return false
  if (modeStore.selected.mode !== mode) return false
  return active === 'preset' ? true : 'pending'
}

/**
 * 切档失败必须被看见。
 * 此前失败只写进 store 的 lastError 然后回滚 selected —— 胶囊静默弹回原档，
 * 用户分不清是"没点中"还是"被固件拒绝"（第一性原则 2：不得模糊失败）。
 * 现在：消费 select() 的返回值 → 弹错误消息 + 该档位显示 3 秒错误态。
 */
const failedSelection = ref<string | null>(null)
let failedTimer: ReturnType<typeof setTimeout> | null = null

function markFailed(key: string) {
  failedSelection.value = key
  if (failedTimer) clearTimeout(failedTimer)
  failedTimer = setTimeout(() => (failedSelection.value = null), 3000)
}

onBeforeUnmount(() => {
  if (failedTimer) clearTimeout(failedTimer)
})

async function runSelection(sel: ModeSelection) {
  const ok = await modeStore.select(sel)
  const key = sel.kind === 'custom' ? 'custom' : sel.mode
  if (ok || (!modeStore.syncing && modeStore.lastSelectionOutcome === 'accepted')) {
    // 成功必须清掉上一次的错误态：否则 3 秒窗口内重试成功会同时挂 active + failed 两个类，
    // 看起来像"切成功了但报错"
    if (failedSelection.value === key) {
      failedSelection.value = null
      if (failedTimer) {
        clearTimeout(failedTimer)
        failedTimer = null
      }
    }
    if (!ok) Message.warning(modeStore.lastErrorOr || '已发送命令，生效未确认')
    return
  }
  // 重入（上一次切换仍在途）不是失败：这次点击根本没有下发，给它标 3 秒错误态是假红。
  // `syncing` 仍为真即可判定是这一条 —— 真正失败的分支在 store 的 finally 里已把它置回 false。
  // （2026-10-06：服务端"先关自定义再写档位"把在途窗口从 ~30ms 拉到 ~150~300ms，
  // 连点胶囊更容易撞上这条分支，所以必须区分"忙"与"失败"。）
  if (modeStore.syncing) {
    Message.info(modeStore.lastErrorOr || '上一次切换尚未完成')
    return
  }
  markFailed(key)
  Message.error(modeStore.lastErrorOr || '切换失败')
}

async function selectPreset(mode: FirmwareMode) {
  await runSelection({ kind: 'preset', mode })
}

async function selectCustom() {
  await runSelection({ kind: 'custom' })
}

const { tempHistory } = storeToRefs(systemInfoStore)

function formatClockTs(at: number) {
  const d = new Date(at)
  const pad = (n: number) => String(n).padStart(2, '0')
  return `${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`
}

const historyWindowSec = ref(120)
const historyOptions = [
  { label: '2 分钟', seconds: 120 },
  { label: '10 分钟', seconds: 600 },
  { label: '1 小时', seconds: 3600 },
]
const visibleTempHistory = computed(() => {
  const count = Math.ceil((historyWindowSec.value * 1000) / TEMP_HISTORY_INTERVAL_MS)
  return tempHistory.value.slice(-count)
})
const historySummary = computed(() => {
  const samples = visibleTempHistory.value
  const cpuValues = samples.flatMap((sample) => (sample.cpu === null ? [] : [sample.cpu]))
  const gpuValues = samples.flatMap((sample) => (sample.gpu === null ? [] : [sample.gpu]))
  const cpuPeak = cpuValues.length ? Math.max(...cpuValues) : null
  const gpuPeak = gpuValues.length ? Math.max(...gpuValues) : null
  const abnormal = samples.filter((sample) =>
    [sample.cpu, sample.gpu].some((value) => {
      if (value === null) return false
      const level = tempLevel(value)
      return level === 'hot' || level === 'critical'
    }),
  ).length
  return { cpuPeak, gpuPeak, abnormal }
})

onMounted(() => {
  void modeStore.refreshObserved()
  void fanStore.resolveController()
})

const tempAxisMax = computed(() =>
  Math.max(100, historySummary.value.cpuPeak ?? 0, historySummary.value.gpuPeak ?? 0),
)
const tempSeries = computed<TrendSeries[]>(() => [
  {
    key: 'cpu',
    label: 'CPU',
    color: chartTheme.value.cpu,
    unit: '°C',
    axis: 'left',
    axisMax: tempAxisMax.value,
    data: visibleTempHistory.value.map((s) => s.cpu),
  },
  {
    key: 'gpu',
    label: 'GPU',
    color: chartTheme.value.gpu,
    unit: '°C',
    axis: 'left',
    axisMax: tempAxisMax.value,
    data: visibleTempHistory.value.map((s) => s.gpu),
  },
])

const tempTimes = computed(() => visibleTempHistory.value.map((s) => formatClockTs(s.at)))
</script>

<template>
  <PageShell class="overview" title="概览" hide-title>
    <div class="home">
      <header class="status-strip">
        <h2>性能模式</h2>
        <div class="mode-seg" role="group" aria-label="性能模式">
          <button
            v-for="mode in modeOptions"
            :key="mode"
            type="button"
            class="mode-btn"
            :class="{
              active: isModeActive('preset', mode) === true,
              pending: isModeActive('preset', mode) === 'pending',
              failed: failedSelection === mode,
            }"
            :aria-pressed="isModeActive('preset', mode) === true"
            :disabled="modeStore.syncing"
            @click="selectPreset(mode)"
          >
            {{ FIRMWARE_MODE_LABELS[mode] }}
          </button>
        </div>
        <span class="divider" aria-hidden="true" />
        <button
          type="button"
          class="mode-btn custom"
          :class="{
            active: isModeActive('custom') === true,
            pending: isModeActive('custom') === 'pending',
            failed: failedSelection === 'custom',
          }"
          title="开启自定义功耗覆盖，具体参数在 CPU 页下发"
          :aria-pressed="isModeActive('custom') === true"
          :disabled="modeStore.syncing"
          @click="selectCustom"
        >
          <SlidersHorizontal :size="18" /> 自定义
        </button>
        <div class="power" title="根据 CPU 和 GPU 负载估算">
          <Zap :size="17" aria-hidden="true" />
          <span>封装功耗估算</span>
          <b>{{ packagePower ?? '—' }} W</b>
          <span v-if="powerStale" class="warn">读数过期</span>
        </div>
        <div class="mode-observed" role="status" aria-live="polite">
          <span>固件档位</span>
          <b>{{ modeStore.firmwareLabel || '未读取' }}</b>
          <em v-if="modeStore.syncing">确认中</em>
          <em v-else-if="modeStore.activeKind === 'pending'" class="warn">待确认</em>
          <em v-if="modeStore.customOverride">自定义覆盖</em>
          <em v-if="modeStore.observedState === 'stale'" class="warn">读数过期</em>
          <em v-else-if="modeStore.observedState === 'error'" class="warn">档位未知</em>
        </div>
      </header>

      <ThermalPanel />

      <div class="lower">
        <section class="panel-card chart-panel">
          <TrendChart
            :series="tempSeries"
            :times="tempTimes"
            height="100%"
            eager
            empty-text="温度历史采样中…"
          >
            <template #heading><h2>温度历史</h2></template>
            <template #actions>
              <div class="history-range" role="group" aria-label="温度历史范围">
                <button
                  v-for="option in historyOptions"
                  :key="option.seconds"
                  type="button"
                  :aria-pressed="historyWindowSec === option.seconds"
                  @click="historyWindowSec = option.seconds"
                >
                  {{ option.label }}
                </button>
              </div>
            </template>
          </TrendChart>
          <div class="summary">
            <span>CPU 峰值 {{ historySummary.cpuPeak ?? '—' }}°C</span>
            <span>GPU 峰值 {{ historySummary.gpuPeak ?? '—' }}°C</span>
            <span :class="{ warn: historySummary.abnormal }"
              >高温样本 {{ historySummary.abnormal }}</span
            >
          </div>
        </section>

        <div class="actions">
          <button
            class="fan-link"
            type="button"
            @pointerdown="preloadPage('fan-curve')"
            @focus="preloadPage('fan-curve')"
            @click="pageStore.setPage('fan-curve')"
          >
            <Fan />编辑风扇曲线<ChevronRight />
          </button>
          <section class="panel-card highlights">
            <h2>
              <button ref="detailsButton" type="button" @click="showDetails">
                功能明细与还原 <ChevronDown :size="20" />
              </button>
            </h2>
            <div class="status-row">
              <Fan />风扇控制 <strong>{{ fanStatus }}</strong>
            </div>
            <div class="status-row">
              <Power />开机自启 <strong>{{ features?.autoStartLabel ?? '读取中' }}</strong>
            </div>
          </section>
          <button
            type="button"
            class="panel-card cpu-link"
            @pointerdown="preloadPage('cpu')"
            @focus="preloadPage('cpu')"
            @click="pageStore.setPage('cpu')"
          >
            <Cpu />调整 CPU 参数<ChevronRight />
          </button>
        </div>
      </div>
    </div>
    <div ref="details" tabindex="-1" aria-label="功能明细与还原" role="region">
      <AppliedFeaturesBoard ref="features" @back="returnToTop" />
    </div>
  </PageShell>
</template>

<style scoped lang="scss">
.overview {
  container-type: size;
}

.home {
  display: grid;
  min-height: calc(100cqh - 34px);
  grid-template-rows: auto auto 1fr;
  grid-template-columns: minmax(0, 1fr);
  gap: clamp(12px, 1.6vh, 20px);
}

h2 {
  font-size: clamp(18px, 1.45vw, 23px);
  font-weight: 700;
}

button {
  cursor: pointer;
  transition: background-color var(--dur-press) var(--ease-out);
}

.status-strip,
.mode-seg,
.mode-btn,
.mode-observed,
.history-range,
.summary {
  display: flex;
  align-items: center;
}

.status-strip {
  gap: clamp(12px, 1.45vw, 24px);
  padding: 2px 1.5% 4px;
}

.mode-seg,
.mode-btn.custom,
.history-range {
  background: var(--bg-inset);
  border: 1px solid var(--hair);
  border-radius: var(--radius-lg);
}

.mode-btn {
  justify-content: center;
  height: clamp(36px, 4.8vh, 46px);
  min-width: clamp(88px, 10vw, 155px);
  font-size: clamp(16px, 1.28vw, 20px);
  font-weight: 600;
  border-radius: var(--radius-lg);
}

.divider {
  height: 26px;
  width: 1px;
  background: var(--hair-strong);
}

.mode-btn.custom {
  gap: 10px;
  box-sizing: content-box;
  color: var(--muted);
}

.mode-btn:hover,
.history-range button:hover {
  background: var(--color-overlay-strong);
}

.mode-btn.active,
.history-range button[aria-pressed='true'],
.fan-link {
  background: var(--action-blue);
  color: white;
}

.mode-btn.pending {
  box-shadow: inset 0 0 0 2px var(--accent);
  color: var(--accent);
}

.mode-btn.failed {
  color: var(--temp-critical);
  background: var(--temp-critical-bg);
  box-shadow: inset 0 0 0 1px var(--temp-critical);
}

.mode-btn:disabled {
  cursor: wait;
  opacity: 0.72;
}

.power {
  margin-left: auto;
  display: flex;
  align-items: center;
  gap: 8px;
  font-size: 14px;
  color: var(--muted);
  b {
    color: var(--ink);
    font-size: 16px;
    font-variant-numeric: tabular-nums;
  }
}
.mode-observed {
  border-left: 1px solid var(--hair-strong);
  padding-left: 1.4vw;
  font-size: 14px;
  color: var(--muted);
  gap: 10px;
  em {
    font-style: normal;
  }
  b {
    color: var(--ink);
  }
}

.warn {
  color: var(--temp-hot);
}

.lower {
  display: grid;
  grid-template-columns: minmax(0, 2.3fr) minmax(300px, 1fr);
  gap: 16px;
}

.chart-panel {
  display: grid;
  grid-template-rows: 1fr auto;
  padding: 14px 18px 10px;
  min-width: 0;
}

.chart-panel :deep(.trend-header) {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 10px 20px;
}

.history-range button {
  min-height: 32px;
  padding: 0 clamp(13px, 1.24vw, 20px);
  font-size: 14px;
  font-weight: 600;
  border-radius: var(--radius-md);
}

.chart-panel :deep(.legend-row) {
  margin: 0 0 0 auto;
}

.chart-panel :deep(.legend-item) {
  .dot {
    width: 24px;
    height: 4px;
    border-radius: 3px;
  }
  .lbl {
    color: var(--ink);
    font-weight: 600;
    font-size: 14px;
  }
  .val {
    display: none;
  }
}

.chart-panel :deep(.trend-chart) {
  display: grid;
  grid-template-rows: auto minmax(165px, 1fr);
  gap: 12px;
}

.summary {
  gap: 24px;
  padding: 4px 0 0 12px;
  font-size: 12px;
  font-variant-numeric: tabular-nums;
  color: var(--muted);
}

.actions {
  display: grid;
  grid-template-rows: 1.2fr 3.4fr 1fr;
  gap: 12px;
  font-weight: 600;
  font-size: clamp(15px, 1.16vw, 18px);
}

.actions button,
.status-row {
  display: flex;
  align-items: center;
  gap: 14px;
  padding-inline: 22px;
  width: 100%;
  border-radius: var(--radius-lg);
  svg {
    width: 1.25em;
    height: 1.25em;
  }
  > :last-child {
    margin-left: auto;
  }
}

.fan-link {
  font-size: clamp(17px, 1.3vw, 21px);
  &:hover {
    filter: brightness(1.1);
  }
}

.highlights {
  display: grid;
  grid-template-rows: 1.1fr 1fr 1fr;
  padding-inline: 22px;
  h2 button {
    padding: 0;
    height: 100%;
    &:hover {
      color: var(--accent);
    }
  }
}

.status-row {
  border-top: 1px solid var(--hair);
  border-radius: 0;
  font-weight: 500;
  padding: 0;
  strong {
    color: var(--accent);
    font-weight: 600;
  }
}

.cpu-link:hover {
  background: var(--accent-dim);
}

@media (max-width: 1150px) {
  .status-strip {
    flex-wrap: wrap;
    gap: 10px;
  }
  .mode-observed {
    flex-wrap: wrap;
  }
}

@media (max-width: 860px) {
  .lower {
    grid-template-columns: 1fr;
  }
  .status-strip {
    flex-wrap: wrap;
  }
  .actions {
    min-height: 260px;
  }
}
</style>
