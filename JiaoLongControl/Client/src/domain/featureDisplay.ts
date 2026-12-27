import { formatValue, type AppliedFeature, type FeatureVerdict } from './appliedFeatures'
import { FIRMWARE_MODE_LABELS, toFirmwareMode } from './modes'
import { SystemPerMode } from '@/utils/bridge'

const units: Record<string, string> = {
  'cpu.long-power': 'W',
  'cpu.short-power': 'W',
  'cpu.temp-wall': '°C',
  'cpu.max-frequency': 'MHz',
  'smu.stapm-limit': 'W',
  'smu.stapm-time': 's',
  'smu.fast-limit': 'W',
  'smu.slow-limit': 'W',
  'smu.slow-time': 's',
  'smu.ppt-rsmu': 'W',
  'smu.vrm-mp1': 'mA',
  'smu.vrm-rsmu': 'mA',
  'smu.edc-mp1': 'mA',
  'smu.edc-rsmu': 'mA',
  'smu.tdc-mp1': 'mA',
  'smu.tdc-rsmu': 'mA',
  'smu.oc-clk': 'MHz',
  'smu.oc-volt': 'mV',
  'smu.temp-limit-mp1': '°C',
  'smu.temp-limit-rsmu': '°C',
  'gpu.core-lock': 'MHz',
  'gpu.memory-lock': 'MHz',
  'gpu.core-offset': 'MHz',
  'gpu.memory-offset': 'MHz',
  'gpu.voltage-boost': '%',
  'gpu.power-limit': 'W',
}

export function featureValue(id: string, value: unknown): string {
  if (value === null || value === undefined) return '—'
  if (id === 'system.performance-mode' && typeof value === 'number') {
    if (value === SystemPerMode.CustomMode) return '自定义功耗'
    const mode = toFirmwareMode(value)
    return mode ? FIRMWARE_MODE_LABELS[mode] : '未知档位'
  }
  if (id === 'keyboard.logo-light' || id === 'gpu.direct-mode') {
    if (value === 1) return '已开启'
    if (value === 0) return '已关闭'
    return '—'
  }
  // CpuTurbo 记录的是睿频开关，明细行描述的是关闭睿频这项限制。
  if (typeof value === 'boolean') {
    const enabled = id === 'cpu.turbo' ? !value : value
    return enabled ? '已开启' : '已关闭'
  }
  const unit = units[id]
  return unit && typeof value === 'number' ? `${value} ${unit}` : formatValue(value)
}

export function featureNote(item: AppliedFeature, verdict: FeatureVerdict) {
  if (item.id === 'gpu.direct-mode') return '更改输出模式需要重启电脑。'
  if (item.id === 'system.performance-mode') return '可在概览切换性能模式。'
  if (item.writePath === null) return '此设置由驱动或其他软件管理，批量还原会跳过此项。'
  if (!item.readback) {
    if (item.id.includes('boot-')) return '仅记录启动偏好，无法核实启动时的执行结果。'
    if (item.group === 'smu') return 'SMU 不提供可靠的实际限制值。'
    if (item.group === 'cpu') return '固件不提供此限制的实际值。'
    if (item.group === 'gpu') return '显卡实时频率无法用来确认锁频目标。'
    return '仅记录设置，无法独立确认是否生效。'
  }
  if (verdict.status === 'read-failed') return '未获取到实际值，可以重新读取。'
  if (verdict.status === 'intent-missing') return '没有找到相应的设置值。'
  if (!verdict.canRemove) return '没有可用于还原的默认值。'
  return ''
}
