<script setup lang="ts">
import { computed, ref, watch, type Ref } from 'vue'
import { useSystemInfoStore } from '@/stores/systemInfo'
import { tempLevel, tempLevelHys } from '@/utils/temperature'
import coolingModule from '@/assets/cooling-module.webp'

const info = useSystemInfoStore()

function useTemperatureLevel(reading: Ref<number | null>) {
  const level = ref(tempLevel(reading.value ?? 0))
  watch(reading, (value) => {
    if (value !== null) level.value = tempLevelHys(value, level.value)
  })
  return level
}

const cpuLevel = useTemperatureLevel(computed(() => info.cpuTempValue))
const gpuLevel = useTemperatureLevel(computed(() => info.gpuTemp))
const sensors = computed(() => [
  {
    name: 'CPU',
    hubX: 350,
    temp: info.cpuTempValue,
    level: cpuLevel.value,
    stale: info.cpuTemp.state === 'stale',
    load: info.cpuUsageValue,
    loadStale: info.cpuUsage.state === 'stale',
  },
  {
    name: 'GPU',
    hubX: 1822,
    temp: info.gpuTemp,
    level: gpuLevel.value,
    stale: info.gpuDynamic.state === 'stale',
    load: info.gpuUtilization,
    loadStale: info.gpuDynamic.state === 'stale',
  },
])

const fanRpm = computed(() => {
  const speed = info.fanSpeedValue
  return speed ? Math.max(speed.CPUFanSpeed, speed.GPUFanSpeed) : null
})

// 缺测不能当作空闲，也不能把部分功耗当作整包估算。
const packagePower = computed(() => {
  const cpu = info.cpuUsageValue
  const gpu = info.gpuUtilization
  if (cpu === null || gpu === null) return null
  return Math.round((cpu * 45 + gpu * 80) / 100)
})

// SVG 与散热模组共用原图坐标系。弧长归一化到 100，超过量程只限制指针，保留实际读数。
const arc = 'M -213.77 95.18 A 234 234 0 1 1 213.77 95.18'
function clampScale(value: number) {
  return Math.max(0, Math.min(100, value))
}
</script>

<template>
  <section class="instruments" aria-label="硬件实时读数">
    <div class="plate">
      <span v-for="i in 4" :key="i" class="screw" aria-hidden="true"></span>
      <div class="assembly" aria-hidden="true">
        <img :src="coolingModule" width="2172" height="724" alt="" draggable="false" />
        <svg viewBox="0 0 2172 724">
          <g
            v-for="sensor in sensors"
            :key="sensor.name"
            :class="sensor.name"
            :transform="`translate(${sensor.hubX} 457)`"
          >
            <g fill="none">
              <path :d="arc" stroke="#181a20" stroke-width="55" />
              <path :d="arc" stroke="#b1b4bd" stroke-width="43" />
              <path :d="arc" stroke="#5a5d62" stroke-width="39" />
              <path
                v-if="sensor.temp !== null"
                :d="arc"
                class="range"
                pathLength="100"
                :stroke-dasharray="`${clampScale(sensor.temp)} 100`"
                stroke-width="40"
                stroke="currentColor"
              />
              <path
                :d="arc"
                pathLength="100"
                stroke="white"
                stroke-width="13"
                stroke-dasharray=".28 2.22"
              />
              <path
                :d="arc"
                pathLength="100"
                stroke="white"
                stroke-width="24"
                stroke-dasharray=".33 9.67"
              />
              <g
                v-if="sensor.temp !== null"
                :transform="`rotate(${(clampScale(sensor.temp) - 50) * 2.28})`"
                stroke-linecap="round"
              >
                <path d="M0 -263V-179" stroke="currentColor" stroke-width="21" />
                <path d="M0 -263V-179" stroke="white" stroke-width="8" />
                <circle cy="-179" r="13" stroke="currentColor" stroke-width="6" fill="white" />
              </g>
            </g>
            <text x="-240" y="149">0</text>
            <text x="240" y="149">100</text>
          </g>
        </svg>
      </div>

      <template v-for="sensor in sensors" :key="sensor.name">
        <div class="temperature" :class="sensor.name">
          <span>{{ sensor.name }} 温度</span>
          <strong :class="sensor.level">
            {{ sensor.temp === null ? '—' : Math.round(sensor.temp) }}<small>°C</small>
          </strong>
          <span v-if="sensor.temp === null" class="warning">无数据</span>
          <span v-else-if="sensor.stale" class="warning">读数过期</span>
          <span v-else-if="sensor.level === 'critical'" class="warning">温度过高</span>
          <span v-else-if="sensor.level === 'hot'" class="warning">高温</span>
        </div>
        <div class="load" :class="sensor.name">
          <span>{{ sensor.name }} 负载{{ sensor.loadStale ? ' · 过期' : '' }}</span>
          <span class="segments" aria-hidden="true">
            <i v-if="sensor.load !== null" :style="{ width: clampScale(sensor.load) + '%' }" />
          </span>
          <b>{{ sensor.load === null ? '—' : Math.round(sensor.load) + '%' }}</b>
        </div>
      </template>

      <div class="telemetry">
        <div title="CPU 和 GPU 风扇中较高的转速">
          <span>风扇转速 <em v-if="info.fanSpeed.state === 'stale'">过期</em></span>
          <strong>{{ fanRpm ?? '—' }}<small>RPM</small></strong>
        </div>
        <div title="根据 CPU 和 GPU 负载估算，非传感器实测">
          <span
            >封装功耗 <em>{{ sensors.some((s) => s.loadStale) ? '估算·过期' : '估算' }}</em></span
          >
          <strong>{{ packagePower ?? '—' }}<small>W</small></strong>
        </div>
      </div>
    </div>
  </section>
</template>

<style scoped lang="scss">
.instruments {
  container-type: inline-size;
}

.plate {
  position: relative;
  isolation: isolate;
  aspect-ratio: 4 / 1;
  border-radius: 1.45cqw;
  color: #fffaf0;
  background:
    repeating-linear-gradient(135deg, #ffffff03 0 1px, transparent 1px 3px),
    linear-gradient(115deg, #424448, #282a2e 30%, #303236 75%, #414348);
  border: 1px solid #15161a;
  box-shadow:
    inset 0 0 0 2px #939598,
    inset 0 0 0 4px #393a3c,
    inset 0 0 0 5px #646569;
  font-size: 1.44cqw;
  font-weight: 600;
  font-variant-numeric: tabular-nums;
  line-height: 1.15;
  text-shadow: 0 1px 2px #16171a;
}

.screw {
  position: absolute;
  width: 1.28cqw;
  height: 1.28cqw;
  border-radius: 50%;
  background:
    radial-gradient(circle, #17181b 0 35%, #434448 37% 48%, transparent 51%),
    linear-gradient(135deg, #ececee, #535458 46%, #aaa);
  box-shadow:
    0 0 0 1px #18191a,
    0 2px 2px #131416;
  &:nth-child(odd) {
    left: 0.96%;
  }
  &:nth-child(even) {
    right: 0.96%;
  }
  &:nth-child(-n + 2) {
    top: 4%;
  }
  &:nth-child(n + 3) {
    bottom: 4%;
  }
}

.CPU {
  --channel: #164aff;
}
.GPU {
  --channel: #ff670e;
}
.assembly {
  position: absolute;
  top: 0;
  left: 17%;
  width: 66%;
  img,
  svg {
    width: 100%;
    height: auto;
    display: block;
  }
  svg {
    position: absolute;
    inset: 0;
  }
  .CPU,
  .GPU {
    color: var(--channel);
  }
  text {
    text-anchor: middle;
    fill: white;
    stroke: #232429;
    stroke-width: 7px;
    paint-order: stroke;
    font:
      bold 40px 'Segoe UI',
      sans-serif;
  }
}

strong {
  display: block;
  font-family: 'Segoe UI', sans-serif;
  font-weight: 800;
  letter-spacing: -0.035em;
  line-height: 1.06;
}

.temperature {
  position: absolute;
  top: 29%;
  width: 18.5%;
  text-align: center;
  font-size: 1.85cqw;
  &.GPU {
    right: 0;
  }
  strong {
    font-size: 6.25cqw;
  }
  small {
    font-size: 0.55em;
    vertical-align: 0.36em;
  }
  .hot,
  .warning {
    color: #ffb674;
  }
  .critical {
    color: #ff8d82;
  }
  .warning {
    font-size: 1.05cqw;
  }
}

.load {
  position: absolute;
  bottom: 6.8%;
  width: 30.5%;
  display: flex;
  align-items: center;
  gap: 1cqw;
  &.CPU {
    left: 3.4%;
  }
  &.GPU {
    right: 3.4%;
  }
  b {
    font-size: 1.85cqw;
  }
}

.segments {
  height: 1.18cqw;
  flex: 1;
  background: #63666b;
  mask: repeating-linear-gradient(
    to right,
    #000 0 calc(100% / 17 - 1px),
    transparent 0 calc(100% / 17)
  );
  i {
    display: block;
    height: 100%;
    background: var(--channel);
  }
}

.telemetry {
  position: absolute;
  bottom: 6%;
  left: 36%;
  width: 28%;
  display: grid;
  grid-template-columns: 1fr 1fr;
  align-items: center;
  padding-block: 0.62cqw;
  border-radius: 0.72cqw;
  border: 1px solid #18191d;
  background: linear-gradient(#47494d, #323337);
  box-shadow:
    inset 0 0 0 1px #84858a,
    inset 0 0 0 3px #28292c,
    0 2px 4px #1119;
  text-align: center;
  font-size: 1.17cqw;
  > div + div {
    border-left: 1px solid #8b8c91;
  }
  em {
    font-size: 0.86em;
    font-style: normal;
    border: 1px solid #999;
    padding: 0 0.3em;
    border-radius: 4px;
  }
  strong {
    font-size: 2.87cqw;
  }
  small {
    margin-left: 0.25em;
    font-size: 0.55em;
    letter-spacing: normal;
  }
}
</style>
