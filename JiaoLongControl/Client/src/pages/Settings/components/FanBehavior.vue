<script setup lang="ts">
import { computed, onMounted } from 'vue'
import SettingCardComponent from '@/components/common/SettingCardComponent.vue'
import { useConfigStore } from '@/stores/config'

const configStore = useConfigStore()
onMounted(() => configStore.fetchConfig())

const fan = computed(() => configStore.config?.Fan)

/**
 * 两个温度跟踪时间常数的可选档位。
 * 数值本身就是设计参数, 因此这里不做换算 —— 显示"5 秒"比显示"响应速度 3 档"更能解释现象。
 */
const attackOptions: Array<{ value: number; label: string }> = [
  { value: 3, label: '3 秒' },
  { value: 5, label: '5 秒' },
  { value: 15, label: '15 秒' },
  { value: 40, label: '40 秒' },
]

const releaseOptions: Array<{ value: number; label: string }> = [
  { value: 20, label: '20 秒' },
  { value: 60, label: '1 分钟' },
  { value: 120, label: '2 分钟' },
  { value: 300, label: '5 分钟' },
]

const currentAttack = computed(() => fan.value?.TempAttackS ?? 5)
const currentRelease = computed(() => fan.value?.TempReleaseS ?? 60)

const attackHint = computed(() => {
  const v = currentAttack.value
  if (v <= 3) return '升温时迅速加速，短暂的温度波动也会影响转速'
  if (v <= 5) return '滤掉短暂波动，持续升温时及时加速'
  if (v <= 15) return '转速更平稳，加速稍慢'
  return '最平稳，但明显升温时风扇反应偏慢'
})

const releaseHint = computed(() => {
  const v = currentRelease.value
  if (v <= 20) return '温度一降就跟着降，转速变化会比较频繁'
  if (v <= 60) return '温度回落后逐渐减速，减少频繁调速'
  if (v <= 120) return '减速更缓慢，高转速持续时间更长'
  return '基本只在温度大幅回落后才降速'
})

function pick(field: 'TempAttackS' | 'TempReleaseS' | 'NoiseTolerance', value: number) {
  if (!configStore.config || configStore.config.Fan[field] === value) return
  configStore.config.Fan[field] = value
  configStore.debouncedSave()
}

/**
 * 控制律切换: 门槛步进(0.1.4 现行) ↔ 伺服巡航。
 * 伺服律的行为差异: 不再"温度越过门槛才动一次、一动一大步", 而是持续平滑跟随
 * —— 陡曲线段(如 82~85℃ 625 RPM/℃)不会再来回拉满再回落, 峰值温度也更低。
 * 两条律共用同一曲线、同一安全件(下限表/看门狗), 随时可切回。
 */
const servoOn = computed(() => fan.value?.ServoMode ?? false)
function pickServo(value: boolean) {
  if (!configStore.config || configStore.config.Fan.ServoMode === value) return
  configStore.config.Fan.ServoMode = value
  configStore.debouncedSave()
}

/**
 * 噪音偏好三档。它同时移动三件事: 曲线整体缩放、不灵敏带宽度、安全下限阈值 ——
 * 只挪其中一个无效(离线重放: 单挪不灵敏带几乎不改变响度, 只改变写入次数)。
 * 不灵敏带宽度**只由这一档决定**(AutoFanControl.RiseGateC/FallGateC 读的是档位表,
 * 不读配置里的 TempHysteresisC), 所以本页不再暴露那个改了也不生效的旋钮。
 */
const noiseOptions: Array<{ value: number; label: string; hint: string }> = [
  { value: 0, label: '安静', hint: '转速整体更低、变化更少，温度会略高一些' },
  { value: 1, label: '均衡', hint: '兼顾噪音与温度' },
  { value: 2, label: '强冷', hint: '转速更高、反应更快，散热更强，噪音更大' },
]

const currentNoise = computed(() => configStore.config?.Fan.NoiseTolerance ?? 1)
const noiseHint = computed(
  () => noiseOptions.find((o) => o.value === currentNoise.value)?.hint ?? '',
)

function pickNoise(value: number) {
  pick('NoiseTolerance', value)
}
</script>

<template>
  <setting-card-component
    title="调速方式"
    :description="
      servoOn ? '转速平滑跟随温度变化，减少反复加速和减速。' : '温度变化超过设定门槛时才调整转速。'
    "
  >
    <template #extra>
      <div class="seg-group">
        <button
          class="seg-opt"
          :aria-pressed="!servoOn"
          :class="!servoOn ? 'seg-selected' : 'text-muted hover:text-ink'"
          @click="pickServo(false)"
        >
          门槛步进
        </button>
        <button
          class="seg-opt"
          :aria-pressed="servoOn"
          :class="servoOn ? 'seg-selected' : 'text-muted hover:text-ink'"
          @click="pickServo(true)"
        >
          伺服巡航
        </button>
      </div>
    </template>
  </setting-card-component>

  <setting-card-component
    v-if="!servoOn"
    title="噪音偏好"
    :description="noiseHint + '。此项也会影响高温时的最低转速。'"
  >
    <template #extra>
      <div class="seg-group">
        <button
          v-for="opt in noiseOptions"
          :key="opt.value"
          class="seg-opt"
          :aria-pressed="currentNoise === opt.value"
          :class="currentNoise === opt.value ? 'seg-selected' : 'text-muted hover:text-ink'"
          @click="pickNoise(opt.value)"
        >
          {{ opt.label }}
        </button>
      </div>
    </template>
  </setting-card-component>

  <setting-card-component v-if="!servoOn" title="升温响应时间" :description="attackHint + '。'">
    <template #extra>
      <div class="seg-group">
        <button
          v-for="opt in attackOptions"
          :key="opt.value"
          class="seg-opt"
          :aria-pressed="currentAttack === opt.value"
          :class="currentAttack === opt.value ? 'seg-selected' : 'text-muted hover:text-ink'"
          @click="pick('TempAttackS', opt.value)"
        >
          {{ opt.label }}
        </button>
      </div>
    </template>
  </setting-card-component>

  <setting-card-component v-if="!servoOn" title="降温响应时间" :description="releaseHint + '。'">
    <template #extra>
      <div class="seg-group">
        <button
          v-for="opt in releaseOptions"
          :key="opt.value"
          class="seg-opt"
          :aria-pressed="currentRelease === opt.value"
          :class="currentRelease === opt.value ? 'seg-selected' : 'text-muted hover:text-ink'"
          @click="pick('TempReleaseS', opt.value)"
        >
          {{ opt.label }}
        </button>
      </div>
    </template>
  </setting-card-component>
</template>
