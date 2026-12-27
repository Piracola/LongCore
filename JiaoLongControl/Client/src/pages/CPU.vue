<script setup lang="ts">
import { Cpu, SlidersHorizontal, Gauge } from '@lucide/vue'
import HardwareHeader from '@/components/common/HardwareHeader.vue'
import cpuImage from '@/assets/cpu-module.webp'
import PageShell from '@/components/common/PageShell.vue'
import ApplyBar from '@/components/common/ApplyBar.vue'
import InfoHint from '@/components/common/InfoHint.vue'

import { ref, computed, watch } from 'vue'
import { Message } from '@arco-design/web-vue'
import { CPU, type CpuInfo } from '@/utils/bridge.ts'
import { useConfigStore } from '@/stores/config'
import { useModeStore } from '@/stores/mode'
import { useSystemInfoStore } from '@/stores/systemInfo'
import type { CpuPowerDataType } from '@/types/config'
import { CPU_CUSTOM_DEFAULTS } from '@/constants'
import { buildCpuPowerRun } from '@/domain/cpuPowerPlan'
import { useCompositeWrite } from '@/composables/useCompositeWrite'
import CompositeSteps from '@/components/common/CompositeSteps.vue'
import { useActivityStore } from '@/stores/activity'

const loading = ref(false)
const configStore = useConfigStore()
const systemInfoStore = useSystemInfoStore()
const modeStore = useModeStore()
void modeStore.refreshObserved().then(() => {
  if (!modeStore.selected) modeStore.syncSelectedFromObserved()
})

// 四态读数裸值（v4 §7）：null = 该通道 error/unavailable，显示「—」；禁止回退 0
const freqMhz = computed(() => systemInfoStore.cpuFreqValue)
const voltV = computed(() => systemInfoStore.cpuVoltValue)
const usagePct = computed(() => systemInfoStore.cpuUsageValue)
const tempC = computed(() => systemInfoStore.cpuTempValue)

// 顶层 await 会把本页变成 async setup 组件：RightSide 的 <Suspense> 必须等它 resolve
// 才渲染，而 GetCpuInfo() 是一次**未缓存的 Win32_Processor WMI 查询**（每次进 CPU 页都跑）。
// 改为后台补齐：首屏立即出，CPU 名称/核心数到位后自行填上。
// fetchConfig 自带 in-flight 去重，App.vue 启动时已在拉，这里只是兜底。
const cpuInfo = ref<CpuInfo | null>(null)
void (async () => {
  if (!configStore.config) await configStore.fetchConfig()
  const infoResult = await CPU.GetCpuInfo()
  if (infoResult.Success) {
    cpuInfo.value = infoResult.Data
  }
})()

// 使用 computed 来简化对配置项的访问，并确保响应。
const CPUData = computed(() => configStore.config?.Cpu)
const SmuData = computed(() => configStore.config?.Smu)

// 只有一套功耗参数（原「均衡/性能/节能/自定义」四张方案表已废除）：
// 首页「自定义」与 CPU 页共用 config.yaml 的 Cpu.Custom，模板沿用 activeProfile 命名。
// 只有一套功耗参数（原「均衡/性能/节能/自定义」四张方案表已废除）：
// 首页「自定义」与 CPU 页共用 config.yaml 的 Cpu.Custom，模板沿用 activeProfile 命名。
const activeProfileTitle = '自定义参数'

// 兜底：Custom 可能因旧配置/反序列化缺字段而不存在。旧写法把它断言成非空，
// 模板里 activeProfile.CpuLongPower 会在渲染期抛错白屏 —— 改成取不到就用出厂值，
// 并把「是否存在真实配置」单独暴露给模板，避免假装读到了。
const activeProfile = computed<CpuPowerDataType>(
  () => CPUData.value?.Custom ?? { ...CPU_CUSTOM_DEFAULTS },
)

// 噪音封顶生效期间, 下发给 EC 的温度墙由封顶值接管(buildCpuPowerRun 里覆盖),
// 这里必须把这件事显示出来 —— 否则用户看到滑条 95℃、实际跑 88℃, 只会以为设置坏了。
const ceilingActive = computed(() => configStore.config?.Fan?.CeilingEnabled ?? false)
const ceilingTempValue = computed(() => configStore.config?.Fan?.CeilingTempWallC ?? 88)

const trackedProfileFields = [
  'CpuLongPower',
  'CpuShortPower',
  'CpuTempWall',
  'CpuMaxFrequency',
  'CpuTurbo',
] as const
function profileSignature(profile: CpuPowerDataType | undefined, curve: number | undefined) {
  return JSON.stringify([
    ...(profile ? trackedProfileFields.map((key) => profile[key]) : []),
    curve ?? null,
  ])
}
const appliedSnapshot = ref<string | null>(null)
const composite = useCompositeWrite()
const activity = useActivityStore()
const pendingCount = computed(() => {
  if (!activeProfile.value || !appliedSnapshot.value) return 0
  const current = trackedProfileFields.map((key) => activeProfile.value[key])
  const previous = JSON.parse(appliedSnapshot.value) as Array<number | boolean | null>
  return (
    current.reduce<number>(
      (count, value, index) => count + (value !== previous[index] ? 1 : 0),
      0,
    ) + (SmuData.value?.CurveOptimizerAll !== previous[trackedProfileFields.length] ? 1 : 0)
  )
})
const applyPhase = computed(() => {
  switch (composite.state.value.phase) {
    case 'running':
      return 'running' as const
    case 'partial':
      return 'partial' as const
    case 'failed':
      return 'failed' as const
    case 'success':
      return 'success' as const
    default:
      return pendingCount.value > 0 ? ('pending' as const) : ('idle' as const)
  }
})
const applyStatus = computed(() => {
  // 从未成功应用过：不能声称「已存盘/已应用」，那是把未知说成事实
  const neverApplied = appliedSnapshot.value === null
  if (applyPhase.value === 'pending') return `${pendingCount.value} 项待应用`
  if (applyPhase.value === 'running') return '正在应用 CPU 设置…'
  if (applyPhase.value === 'partial') return '部分设置未应用，已应用的设置会保留'
  if (applyPhase.value === 'failed') return composite.state.value.message || '应用失败'
  if (applyPhase.value === 'success') return composite.state.value.message || '已应用'
  return neverApplied ? '设置自动保存，应用后切换为自定义功耗' : '设置已保存，生效未确认'
})

// 改参数即存盘（只落 config.yaml，不碰硬件）：避免"调完滑条没点应用，重启就没了"。
// 真正的下发只在「应用」里发生（见 buildCpuPowerRun）。
//
// 关键守卫：配置改为后台加载后，**首次进入页面时配置从 undefined 变成有值**本身就会
// 触发本 watch —— 那不是用户意图，只是"数据到了"。改造前顶层 await 让配置在 setup 期
// 就位，watch 注册时不触发，故本守卫以前不需要。必须像 GPU.vue:104-109 那样区分二者，
// 否则「只是浏览 CPU 页」就会触发一次 Config.SetConfig 落盘。
// 由各滑条 @change / @input 置位，与 GPU.vue 的 userTouched 同一套语义。
const userTouched = ref(false)

watch(
  () => JSON.stringify([CPUData.value?.Custom, SmuData.value?.CurveOptimizerAll]),
  () => {
    if (!composite.isBusy.value) composite.reset()
    if (!userTouched.value) return
    configStore.debouncedSave()
  },
)

// 统一应用逻辑 —— 复合写入逐步结果模型（v4 §8.3）：顺序写 7 项，
// 中途失败立即中止、保留已生效项、显式暴露「部分应用」；不做任何回滚。
async function handleApplyAll() {
  // 缺 HarmonyOS 配置时不静默 return —— 用户点了应用必须有反馈
  if (!CPUData.value?.Custom) {
    Message.error('未读到 CPU 参数，请重新打开 CPU 设置')
    return
  }
  const p = activeProfile.value
  const coValue = configStore.config?.Smu?.CurveOptimizerAll ?? 0

  loading.value = true
  try {
    // 逐步计划收敛在 domain/cpuPowerPlan.ts —— 首页胶囊的「自定义」走同一份，不再各写一套
    const event = await composite.run(buildCpuPowerRun('user', p, coValue))

    // 结果反馈：逐项摘要 + 部分应用显式提示（v4 §10 复合操作交互模型）
    const { ok, failed, skipped } = composite.summary.value
    if (event.partialApplied) {
      Message.warning(
        `${ok} 项命令已接受，第 ${event.steps.findIndex((s) => s.status === 'failed') + 1} 项「${event.steps.find((s) => s.status === 'failed')?.label}」失败，其余未执行。已应用的设置会保留。`,
      )
    } else if (failed) {
      Message.error(composite.state.value.message || '应用失败')
    } else {
      Message.success(`已完成 ${ok} 项操作${skipped > 0 ? `，跳过 ${skipped} 项` : ''}`)
      appliedSnapshot.value = profileSignature(p, coValue)
    }

    activity.record({
      source: 'user',
      intent: `应用 CPU 功耗参数「${activeProfileTitle}」`,
      requestedValue: `${p.CpuLongPower}W/${p.CpuShortPower}W`,
      outcome: event.partialApplied ? 'partial' : failed ? 'failed' : 'applied',
      reversible: 'b',
    })
  } finally {
    loading.value = false
    // 本页写入以「打开自定义功耗覆盖」为第一步：同步首页胶囊，避免两套选择器各说各话。
    // 放在 finally 里且自带 catch —— 同步胶囊失败不应让本页卡在 busy，
    // 也不应吞掉上面已经向用户报告的结果。
    try {
      await modeStore.refreshObserved()
      modeStore.syncSelectedFromObserved()
    } catch {
      /* 胶囊同步失败不影响本页已完成的写入 */
    }
  }
}

async function followFirmware() {
  const ok = await modeStore.followFirmware()
  if (ok) {
    const label = modeStore.firmwareLabel || '固件档位'
    Message.success(`已关闭自定义功耗覆盖，CPU 功耗改由「${label}」固件表管理`)
  } else {
    Message.error(modeStore.lastErrorOr || '关闭自定义功耗失败')
  }
}

// 重置为出厂默认参数（只改参数并存盘，不下发硬件）
async function handleReset() {
  if (!CPUData.value?.Custom) return
  Object.assign(CPUData.value.Custom, CPU_CUSTOM_DEFAULTS)
  const saveRes = await configStore.saveConfig()
  if (saveRes?.Success) {
    Message.info('CPU 默认参数已保存，曲线偏移保持不变')
  } else {
    Message.error(saveRes?.Message || '重置值保存失败')
  }
}
</script>

<template>
  <PageShell v-if="CPUData?.Custom" title="CPU 设置" hide-title>
    <HardwareHeader
      :image="cpuImage"
      :title="cpuInfo?.Name || 'CPU 设置'"
      :detail="cpuInfo ? `${cpuInfo.Cores} 核心 · ${cpuInfo.Threads} 线程` : '正在读取处理器信息…'"
      :metrics="[
        {
          label: '核心频率',
          value: freqMhz === null ? null : (freqMhz / 1000).toFixed(2),
          unit: 'GHz',
          stale: systemInfoStore.cpuFreq.state === 'stale',
        },
        {
          label: '电压',
          value: voltV?.toFixed(3),
          unit: 'V',
          stale: systemInfoStore.cpuVolt.state === 'stale',
        },
        {
          label: 'CPU 负载',
          value: usagePct,
          unit: '%',
          stale: systemInfoStore.cpuUsage.state === 'stale',
        },
        {
          label: 'CPU 温度',
          value: tempC,
          unit: '°C',
          stale: systemInfoStore.cpuTemp.state === 'stale',
        },
      ]"
    />
    <div class="control-grid">
      <section class="panel-card control-panel">
        <h2 class="section-label"><SlidersHorizontal />功耗与频率</h2>
        <div class="control-fields">
          <!-- 短时功耗限制(PL1) -->
          <div class="space-y-2">
            <div class="field-label">
              <span class="flex items-center gap-1"
                >长时功耗上限（SPL）
                <InfoHint text="持续高负载时，CPU 会尽量把功耗控制在这个范围内。"
              /></span>
              <span class="tnum">{{ activeProfile.CpuLongPower }} W</span>
            </div>
            <a-slider
              v-model="activeProfile.CpuLongPower"
              aria-label="长时功耗上限"
              :disabled="loading"
              :min="30"
              :max="105"
              class="w-full"
              @change="userTouched = true"
            />
          </div>

          <!-- 长时功耗限制(PL2) -->
          <div class="space-y-2">
            <div class="field-label">
              <span class="flex items-center gap-1"
                >短时功耗上限（SPPT）
                <InfoHint text="短时加速允许的功耗，持续运行后会回到长时上限。"
              /></span>
              <span class="tnum">{{ activeProfile.CpuShortPower }} W</span>
            </div>
            <a-slider
              v-model="activeProfile.CpuShortPower"
              aria-label="短时功耗上限"
              :disabled="loading"
              :min="30"
              :max="120"
              class="w-full"
              @change="userTouched = true"
            />
          </div>

          <!-- 核心电压偏移 (Curve Optimizer) -->
          <div class="space-y-2">
            <div class="field-label">
              <span class="flex items-center gap-1"
                >全核曲线偏移（CO） <InfoHint text="与 SMU 页共用。负值过大可能导致系统不稳定。"
              /></span>
              <span class="tnum">{{ configStore.config?.Smu?.CurveOptimizerAll ?? 0 }}</span>
            </div>
            <a-slider
              v-if="SmuData"
              v-model="SmuData.CurveOptimizerAll"
              aria-label="全核曲线偏移"
              :disabled="loading"
              :min="-30"
              :max="0"
              class="w-full"
              @change="userTouched = true"
            />
          </div>

          <!-- CPU 温度。-->
          <div class="space-y-2">
            <div class="field-label">
              <span class="flex items-center gap-1">
                CPU 温度上限
                <InfoHint text="达到这个温度时，CPU 会降低频率。" />
                <span v-if="ceilingActive" class="text-sm text-gray-400">
                  （噪音封顶设为 {{ ceilingTempValue }} °C）
                </span>
              </span>
              <span class="tnum">{{ activeProfile.CpuTempWall }} °C</span>
            </div>
            <a-slider
              v-model="activeProfile.CpuTempWall"
              aria-label="CPU 温度上限"
              :disabled="loading"
              :min="60"
              :max="100"
              class="w-full"
              @change="userTouched = true"
            />
          </div>

          <!-- 最大频率频。-->
          <div class="space-y-2">
            <div class="field-label">
              <span class="flex items-center gap-1"
                >最大睿频 <InfoHint text="降低频率上限可以减少发热，也可能降低性能。"
              /></span>
              <span class="tnum">{{ (activeProfile.CpuMaxFrequency / 1000).toFixed(1) }} GHz</span>
            </div>
            <a-slider
              v-model="activeProfile.CpuMaxFrequency"
              aria-label="最大频率"
              :disabled="loading"
              :min="2000"
              :max="5400"
              :step="100"
              class="w-full"
              @change="userTouched = true"
            />
          </div>
        </div>

        <ApplyBar
          :phase="applyPhase"
          :status-text="applyStatus"
          :busy="loading"
          apply-label="应用 CPU 设置"
          reset-label="重置功耗参数"
          @reset="handleReset"
          @apply="handleApplyAll"
        />
        <CompositeSteps
          :steps="composite.state.value.steps"
          :partial="composite.state.value.partialApplied"
          :message="composite.state.value.message"
        />
      </section>
      <aside class="control-stack">
        <section class="panel-card control-panel">
          <h2 class="section-label"><Gauge />功耗控制</h2>
          <dl class="data-rows">
            <div>
              <dt>固件档位</dt>
              <dd>{{ modeStore.firmwareLabel || '未读取' }}</dd>
            </div>
            <div>
              <dt>当前策略</dt>
              <dd>
                {{
                  modeStore.observedState === 'stale'
                    ? '读数过期'
                    : !modeStore.firmwareLabel
                      ? '未确认'
                      : modeStore.customOverride
                        ? '自定义功耗'
                        : '跟随固件档位'
                }}
              </dd>
            </div>
          </dl>
          <button
            v-if="modeStore.customOverride"
            type="button"
            class="btn-ghost w-full mt-4"
            :disabled="modeStore.syncing || loading"
            @click="followFirmware"
          >
            跟随固件档位
          </button>
        </section>
        <section class="panel-card control-panel">
          <h2 class="section-label"><Cpu />处理器</h2>
          <dl class="data-rows">
            <div>
              <dt>基础频率</dt>
              <dd>
                {{ cpuInfo?.BaseFreqMhz ? (cpuInfo.BaseFreqMhz / 1000).toFixed(1) + ' GHz' : '—' }}
              </dd>
            </div>
            <div>
              <dt>物理核心编号</dt>
              <dd>{{ cpuInfo?.Cores ? '0 – ' + (cpuInfo.Cores - 1) : '—' }}</dd>
            </div>
          </dl>
          <p class="control-note mt-4">
            全核曲线偏移与 SMU 页共用。负值过大可能导致死机，重置功耗参数会保留该偏移。
          </p>
        </section>
      </aside>
    </div>
  </PageShell>
  <div v-else class="flex items-center justify-center h-full"><a-spin dot /></div>
</template>
