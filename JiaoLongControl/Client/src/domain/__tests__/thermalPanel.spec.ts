import { mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { nextTick } from 'vue'
import { FAN_MAX_RPM } from '@/constants'
import ThermalPanel from '@/components/common/ThermalPanel.vue'
import { useSystemInfoStore } from '@/stores/systemInfo'
import { okReading, staleReading } from '@/utils/reading'
import { CPU } from '@/utils/bridge'

beforeEach(() => {
  setActivePinia(createPinia())
})

afterEach(() => {
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

const gpu = {
  GpuTemperature: 62,
  GpuUtilization: 18,
  MemoryUtilization: 0,
  CoreClock: 0,
  MemoryClock: 0,
}

it('两个独立转速表使用实际转速，温度变化不会带动指针', async () => {
  const info = useSystemInfoStore()
  info.cpuTemp = okReading(68)
  info.gpuDynamic = okReading(gpu)
  const cpu = FAN_MAX_RPM / 2
  info.fanSpeed = okReading({ CPUFanSpeed: cpu, GPUFanSpeed: FAN_MAX_RPM })
  expect(info.gpuFanSpeed).toBe(FAN_MAX_RPM)
  const panel = mount(ThermalPanel)
  expect(panel.get('g.CPU .range').attributes('stroke-dasharray')).toBe('50 100')
  expect(panel.get('g.GPU .range').attributes('stroke-dasharray')).toBe('100 100')
  expect(panel.get('.rpm.CPU').text()).toContain(String(cpu))
  expect(panel.get('.rpm.GPU').text()).toContain(String(FAN_MAX_RPM))
  expect(panel.get('.telemetry .CPU strong').text()).toContain('68')
  expect(panel.get('.telemetry .GPU strong').text()).toContain('62')
  info.cpuTemp = okReading(102)
  await nextTick()
  expect(panel.get('g.CPU .range').attributes('stroke-dasharray')).toBe('50 100')
  expect(panel.get('.temperature.CPU').text()).toContain('102')
  expect(panel.get('.temperature.CPU').text()).toContain('温度过高')
  panel.unmount()
})

it('未读、真零、过期分别展示，过期样本不填入历史曲线', async () => {
  const info = useSystemInfoStore()
  info.cpuUsage = okReading(0)
  const panel = mount(ThermalPanel)
  expect(panel.find('.range').exists()).toBe(false)
  expect(panel.get('.temperature.CPU').text()).toContain('无数据')
  expect(panel.get('.load.CPU').text()).toContain('0%')
  expect(panel.get('.telemetry div:last-child strong').text()).toContain('—')
  info.cpuTemp = staleReading(okReading(70))
  info.fanSpeed = staleReading(okReading({ CPUFanSpeed: 0, GPUFanSpeed: FAN_MAX_RPM + 100 }))
  info.gpuDynamic = okReading({ ...gpu, GpuUtilization: 0 })
  await nextTick()
  expect(panel.get('.temperature.CPU').text()).toContain('读数过期')
  expect(panel.get('.rpm.CPU strong').text()).toBe('0')
  expect(panel.get('.rpm.GPU strong').text()).toBe(String(FAN_MAX_RPM + 100))
  expect(panel.get('g.GPU .range').attributes('stroke-dasharray')).toBe('100 100')
  expect(panel.get('.rpm.GPU').text()).toContain('读数过期')
  info.snapshotTemps()
  expect(info.tempHistory[0]).toMatchObject({ cpu: null, gpu: 62 })
  panel.unmount()
})

it('宿主返回的温度哨兵 255 不能进入读数缓存或触发虚假高温', async () => {
  vi.useFakeTimers()
  let value = 255
  const bridge = {
    CPU: {
      GetCPUThermometer: () => ({
        toJson: () => JSON.stringify({ Success: true, Data: value }),
      }),
    },
  }
  vi.stubGlobal('chrome', { webview: { hostObjects: { bridge } } })
  await expect(CPU.GetCPUThermometer()).rejects.toThrow('CPU 温度读取失败')
  value = 102
  vi.advanceTimersByTime(60000)
  expect(await CPU.GetCPUThermometer()).toMatchObject({ Success: true, Data: 102 })
})
