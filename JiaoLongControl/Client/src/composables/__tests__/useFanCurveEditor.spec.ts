import { beforeEach, describe, expect, it, vi } from 'vitest'
import { Message } from '@arco-design/web-vue'
import { useConfigStore } from '@/stores/config'
import { readFileSync } from 'node:fs'
import { join } from 'node:path'
import { defineComponent, h } from 'vue'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { useFanCurveEditor } from '@/composables/useFanCurveEditor'

/**
 * 曲线页「交还 EC 固件温控」出口（2026-10-06：随「风扇」页删除挪到曲线页）。
 *
 * 这条路径是风扇唯一的 C 级出路，必须真下发、真落盘：
 * 停曲线服务 → Fan.RemoveFanSpeed → Fan.Enabled=false 落盘。
 * 只改前端内存是不够的 —— 下次开机 SelfStart 会按 BootAdvancedFanControlSystem
 * 把曲线重新拉起，用户以为交还了、实际没有。
 *
 * 反向验证：任一步失败都不得报成功，且失败后的步骤不得执行。
 */

interface Call {
  namespace: string
  method: string
  args: unknown[]
}

let calls: Call[] = []
let savedConfigs: Array<Record<string, unknown>> = []
let failOn: (namespace: string, method: string) => boolean = () => false
/**
 * 回读直接抛异常：让桩的 `toJson()` 抛 → `call()` 返回 rejected promise（宿主 IPC 异常的形态）。
 * 用于覆盖回读的 `catch` 分支 —— 以前只有 `hostFail`（`{Success:false, Data:null}`），
 * `catch { return stopped: true }` 这类危险实现不会被任何用例抓到。
 */
let throwOn: (namespace: string, method: string) => boolean = () => false
let isRunning = true
/**
 * `AutoFan.Stop` 报失败之后，回读 `AutoFan.IsRunning` 应该读到什么。
 * true = 服务确实还在跑（诚实的失败）；false = 命令报失败但服务其实真的停了 ——
 * 后端历史上真停成功也会报 false，正是靠回读把这条假红纠回来（FIX-1）。
 * 命令报成功时一律按"已停"建模（真停）。
 */
let runningAfterStop = true

const CONFIG = {
  Version: 'test',
  App: { Theme: 'dark' },
  Fan: {
    Enabled: true,
    FanCurveMerge: false,
    // 噪音封顶：默认关。开启态用例自己打开并在 finally 里关回去（CONFIG 是模块级共享对象）
    CeilingEnabled: false,
    RpmCap: 3500,
    CeilingTempWallC: 88,
    CeilingAutoApplyOnBoot: false,
    CpuFanCurve: [],
    GpuFanCurve: [],
  },
}

function hostOk(data: unknown) {
  return {
    toJson: () =>
      JSON.stringify({ Success: true, Message: 'ok', Data: data === undefined ? null : data }),
  }
}

function hostFail(message: string) {
  return { toJson: () => JSON.stringify({ Success: false, Message: message, Data: null }) }
}

/** 与 appliedFeaturesBoard.spec.ts 同一套宿主桩：键 = bridge.ts 里 raw.* 的真实命名空间 */
function installHost(): void {
  const makeNamespace = (namespace: string) =>
    new Proxy(
      {},
      {
        get: (_target, method) => {
          if (typeof method !== 'string' || method === 'then') return undefined
          return (...args: unknown[]) => {
            calls.push({ namespace, method, args })
            const failed = failOn(namespace, method)
            // 停服务本身会改变运行态：成功 = 已停，失败 = 由 runningAfterStop 指定
            if (namespace === 'AutoFan' && method === 'Stop') {
              isRunning = failed ? runningAfterStop : false
            }
            if (throwOn(namespace, method)) {
              return {
                toJson: () => {
                  throw new Error('注入的宿主异常')
                },
              }
            }
            if (failed) return hostFail('注入的失败')
            // 后端 SetNoiseCeiling / UpdateFanCeiling 会把「已启用 + 两个上限」落盘 ——
            // 桩必须照做，否则「开关下达后界面会不会跟着变」根本验不到。
            if (namespace === 'AutoFan' && method === 'SetNoiseCeiling') {
              const enabled = Boolean(args[0])
              CONFIG.Fan.CeilingEnabled = enabled
              if (enabled) {
                CONFIG.Fan.RpmCap = Number(args[1])
                CONFIG.Fan.CeilingTempWallC = Number(args[2])
              }
            }
            if (namespace === 'AutoFan' && method === 'SaveNoiseCeilingProfile') {
              CONFIG.Fan.RpmCap = Number(args[0])
              CONFIG.Fan.CeilingTempWallC = Number(args[1])
            }
            if (namespace === 'AutoFan' && method === 'SetCeilingAutoApplyOnBoot') {
              CONFIG.Fan.CeilingAutoApplyOnBoot = Boolean(args[0])
            }
            if (namespace === 'Fan' && method === 'RemoveFanSpeed') {
              // 公开的 RemoveFanSpeed = 用户主动交还：后端会收回封顶和启动自动应用意愿。
              CONFIG.Fan.CeilingEnabled = false
              CONFIG.Fan.CeilingAutoApplyOnBoot = false
            }
            if (namespace === 'ConfigCtrl' && method === 'GetConfig') {
              return hostOk(JSON.parse(JSON.stringify(CONFIG)))
            }
            if (namespace === 'ConfigCtrl' && method === 'SetConfig') {
              savedConfigs.push(JSON.parse(String(args[0] ?? '{}')))
              return hostOk(null)
            }
            if (namespace === 'AutoFan' && method === 'IsRunning') return hostOk(isRunning)
            return hostOk(null)
          }
        },
      },
    )

  const bridge = new Proxy(
    {},
    {
      get: (_target, namespace) => {
        if (typeof namespace !== 'string' || namespace === 'then') return undefined
        return makeNamespace(namespace)
      },
    },
  )

  Object.defineProperty(window, 'chrome', {
    configurable: true,
    writable: true,
    value: {
      webview: {
        hostObjects: { bridge },
        postMessage: () => {},
        addEventListener: () => {},
        removeEventListener: () => {},
      },
    },
  })
}

let editor: ReturnType<typeof useFanCurveEditor>

const Harness = defineComponent({
  setup() {
    editor = useFanCurveEditor()
    return () => h('div')
  },
})

async function mountEditor() {
  const wrapper = mount(Harness, { global: { plugins: [createPinia()] } })
  await flushPromises()
  return wrapper
}

function countOf(namespace: string, method: string): number {
  return calls.filter((c) => c.namespace === namespace && c.method === method).length
}

beforeEach(() => {
  calls = []
  savedConfigs = []
  failOn = () => false
  throwOn = () => false
  isRunning = true
  runningAfterStop = true
  CONFIG.Fan.CeilingAutoApplyOnBoot = false
  setActivePinia(createPinia())
  installHost()
})

describe('曲线页「交还 EC 固件温控」出口', () => {
  it('真发 AutoFanControl.Stop + Fan.RemoveFanSpeed，并把 Fan.Enabled=false 落盘', async () => {
    const wrapper = await mountEditor()

    const ok = await editor.handleHandoffToEc()
    await flushPromises()

    expect(ok).toBe(true)
    expect(countOf('AutoFan', 'Stop')).toBe(1)
    expect(countOf('Fan', 'RemoveFanSpeed')).toBe(1)
    expect(savedConfigs).toHaveLength(1)
    expect((savedConfigs[0]!.Fan as Record<string, unknown>).Enabled).toBe(false)
    // 三步逐项结果都在，没有「只报一句话」
    expect(editor.composite.state.value.steps.map((s) => s.status)).toEqual([
      'success',
      'success',
      'success',
      'skipped', // 未启用噪音封顶 → 「关闭噪音封顶」跳过（启用时是必需步骤）
    ])
    expect(editor.composite.state.value.phase).toBe('success')

    wrapper.unmount()
  })

  it('FIX-D：曲线服务没在跑也照样发 Stop（幂等），撤掩码 + 落盘不受影响', async () => {
    // 旧实现自认为"没在跑"就短路不发 Stop。那是一个 TOCTOU：并发的 Start（开机自启 /
    // 另一个页面刚打开曲线开关）会在自读之后把曲线拉起来，被跳过的 Stop 于是让下一步的
    // Fan.RemoveFanSpeed 撤掉的 0xB20 掩码立刻被曲线下一拍写回来。
    // Stop() 现在幂等（没在跑也返回 Success=true），这个短路已无存在理由。
    isRunning = false
    const wrapper = await mountEditor()

    expect(await editor.handleHandoffToEc()).toBe(true)
    expect(countOf('AutoFan', 'Stop')).toBe(1)
    expect(countOf('Fan', 'RemoveFanSpeed')).toBe(1)
    expect((savedConfigs[0]!.Fan as Record<string, unknown>).Enabled).toBe(false)

    wrapper.unmount()
  })

  it('FIX-D：自认为没在跑、宿主其实刚被并发 Start 拉起 → 中止，不撤掩码（旧短路会假绿）', async () => {
    // 竞态的判别用例：自读说"没在跑"，Stop 之后的独立回读却说"仍在跑"（就是那次并发 Start）。
    // 旧短路实现读到 isRunning=false 就直接返回 stopped:true，于是掩码被撤 —— 而曲线还在写，
    // 掩码下一拍就被写回来，界面却报「已交还 EC」。
    isRunning = false
    failOn = (ns, m) => ns === 'AutoFan' && m === 'Stop'
    runningAfterStop = true
    const wrapper = await mountEditor()

    expect(await editor.handleHandoffToEc()).toBe(false)
    expect(countOf('Fan', 'RemoveFanSpeed')).toBe(0)
    expect(savedConfigs).toHaveLength(0)
    expect(editor.composite.state.value.steps[0]!.message).toContain('独立回读确认仍在运行')

    wrapper.unmount()
  })

  it('回读抛异常（reject）→ 中止，不撤掩码、不落盘、不报成功', async () => {
    // catch 分支的覆盖：读不到运行态只能按"未确认已停止"中止。
    // 若写成 `catch { return { stopped: true } }`，掩码就会被盲撤（曲线下一拍写回来）。
    failOn = (ns, m) => ns === 'AutoFan' && m === 'Stop'
    throwOn = (ns, m) => ns === 'AutoFan' && m === 'IsRunning'
    const wrapper = await mountEditor()

    expect(await editor.handleHandoffToEc()).toBe(false)
    expect(countOf('Fan', 'RemoveFanSpeed')).toBe(0)
    expect(savedConfigs).toHaveLength(0)
    expect(editor.composite.state.value.phase).toBe('failed')
    expect(editor.composite.state.value.steps[0]!.message).toContain('回读异常')

    wrapper.unmount()
  })

  it('停服务失败且回读确认仍在跑 → 不得继续撤掩码，也不得报成功', async () => {
    failOn = (ns, m) => ns === 'AutoFan' && m === 'Stop'
    const wrapper = await mountEditor()

    expect(await editor.handleHandoffToEc()).toBe(false)
    expect(countOf('Fan', 'RemoveFanSpeed')).toBe(0)
    expect(savedConfigs).toHaveLength(0)
    expect(editor.composite.state.value.phase).toBe('failed')
    // 判据来自独立回读，不是命令返回值
    expect(editor.composite.state.value.steps[0]!.message).toContain('独立回读确认仍在运行')

    wrapper.unmount()
  })

  it('FIX-1：Stop 报失败但回读 IsRunning=false → 视为已停，照常撤掩码 + 落盘', async () => {
    // 后端曾把「真停成功」报成 Success=false。调用侧若只信返回值就会中止，
    // 于是 0xB20 手动掩码不撤、EC 温控接不回来 —— 界面只给「未确认移除成功」。
    failOn = (ns, m) => ns === 'AutoFan' && m === 'Stop'
    runningAfterStop = false
    const wrapper = await mountEditor()

    expect(await editor.handleHandoffToEc()).toBe(true)
    expect(countOf('AutoFan', 'Stop')).toBe(1)
    // 关键：后续步骤照常执行
    expect(countOf('Fan', 'RemoveFanSpeed')).toBe(1)
    expect(savedConfigs).toHaveLength(1)
    expect((savedConfigs[0]!.Fan as Record<string, unknown>).Enabled).toBe(false)
    expect(editor.composite.state.value.steps.map((s) => s.status)).toEqual([
      'success',
      'success',
      'success',
      'skipped', // 未启用噪音封顶 → 「关闭噪音封顶」跳过（启用时是必需步骤）
    ])
    expect(editor.composite.state.value.steps[0]!.message).toContain('独立回读确认已停止')

    wrapper.unmount()
  })

  it('FIX-1：回读本身失败 → 按「未确认」处理，中止且不撤掩码（unknown ≠ stopped）', async () => {
    // 读不到就不能当"已停"用：没确认就撤掩码，曲线下一拍会把掩码写回来。
    failOn = (ns, m) => ns === 'AutoFan' && (m === 'Stop' || m === 'IsRunning')
    const wrapper = await mountEditor()

    expect(await editor.handleHandoffToEc()).toBe(false)
    expect(countOf('Fan', 'RemoveFanSpeed')).toBe(0)
    expect(savedConfigs).toHaveLength(0)
    expect(editor.composite.state.value.steps[0]!.message).toContain('未确认已停止')

    wrapper.unmount()
  })

  it('FIX-2：曲线开关关掉也必须交还 EC（Stop + RemoveFanSpeed + 落盘 false）', async () => {
    // 旧实现只 Stop + 落盘：掩码仍置位、EC 温控仍被绕开，
    // 而 README/KNOWN_ISSUES 写的是「关掉曲线开关即交还 EC」。
    const wrapper = await mountEditor()

    expect(await editor.handleServiceToggle(false)).toBe(true)
    expect(countOf('AutoFan', 'Stop')).toBe(1)
    expect(countOf('Fan', 'RemoveFanSpeed')).toBe(1)
    expect(savedConfigs).toHaveLength(1)
    expect((savedConfigs[0]!.Fan as Record<string, unknown>).Enabled).toBe(false)
    expect(editor.composite.state.value.phase).toBe('success')

    wrapper.unmount()
  })

  it('FIX-2：关开关时撤掩码失败 → 报失败并返回 false，绝不报成功', async () => {
    failOn = (ns, m) => ns === 'Fan' && m === 'RemoveFanSpeed'
    const wrapper = await mountEditor()

    expect(await editor.handleServiceToggle(false)).toBe(false)
    expect(countOf('AutoFan', 'Stop')).toBe(1)
    expect(savedConfigs).toHaveLength(0)

    wrapper.unmount()
  })

  it('落盘失败 → 报部分应用（前两步已生效不撤销），绝不报成功', async () => {
    failOn = (ns, m) => ns === 'ConfigCtrl' && m === 'SetConfig'
    const wrapper = await mountEditor()

    expect(await editor.handleHandoffToEc()).toBe(false)
    expect(countOf('AutoFan', 'Stop')).toBe(1)
    expect(countOf('Fan', 'RemoveFanSpeed')).toBe(1)
    expect(editor.composite.state.value.phase).toBe('partial')
    expect(editor.composite.state.value.partialApplied).toBe(true)
    expect(editor.composite.state.value.message).toContain('部分应用')

    wrapper.unmount()
  })

  it('启用噪音封顶时交还 EC：必须先真发 SetNoiseCeiling(false)，再落盘 Enabled=false', async () => {
    // 封顶开着时 Fan.Enabled 一定是 true（后端 UpdateFanCeiling 写的）。交还只落盘
    // Fan.Enabled=false 而把封顶留在配置里，下次开机 SelfStart 的 ceiling 分支会把曲线
    // 重新拉起来 —— 用户看到的是"明明交还了，开机又自己回来"。
    CONFIG.Fan.CeilingEnabled = true
    try {
      const wrapper = await mountEditor()

      expect(await editor.handleHandoffToEc()).toBe(true)
      expect(countOf('AutoFan', 'SetNoiseCeiling')).toBe(1)
      const order = calls.map((c) => `${c.namespace}.${c.method}`)
      expect(order.indexOf('AutoFan.SetNoiseCeiling')).toBeGreaterThan(-1)
      // 关封顶排在三步之后：此时 Fan.Enabled 已落盘为 false，后端 UpdateFanCeiling(false)
      // 保存 Config 时看到的就是「已交还 + 无封顶」这份自洽配置。
      expect(order.indexOf('AutoFan.SetNoiseCeiling')).toBeGreaterThan(
        order.indexOf('ConfigCtrl.SetConfig'),
      )
      expect(editor.composite.state.value.steps.map((s) => s.status)).toEqual([
        'success',
        'success',
        'success',
        'success',
      ])

      wrapper.unmount()
    } finally {
      CONFIG.Fan.CeilingEnabled = false
    }
  })

  it('主动交还 EC 会同时关闭启动时自动应用，避免下次启动又被重新接管', async () => {
    CONFIG.Fan.CeilingEnabled = true
    CONFIG.Fan.CeilingAutoApplyOnBoot = true
    try {
      const wrapper = await mountEditor()

      expect(await editor.handleHandoffToEc()).toBe(true)
      await flushPromises()

      expect(CONFIG.Fan.CeilingAutoApplyOnBoot).toBe(false)
      expect(editor.ceilingAutoApply.value).toBe(false)

      wrapper.unmount()
    } finally {
      CONFIG.Fan.CeilingEnabled = false
      CONFIG.Fan.CeilingAutoApplyOnBoot = false
    }
  })
})

describe('噪音封顶参数下发', () => {
  it('一次拖动只发一次 SetNoiseCeiling（滑块每走一步都会触发 change）', async () => {
    // 2026-11-02 现场：滑块每走一步就发一整条事务（开功耗子状态 + 四次 EC 写入 + 存盘，
    // 实测 1.2~1.6 秒，全程占着宿主 UI 线程），一次拖动排出几十条，后面的调用等满 8 秒，
    // 界面只剩一摞「桥接调用超时」。去抖后一条拖动只该落地一次。
    CONFIG.Fan.CeilingEnabled = true
    try {
      const wrapper = await mountEditor()

      editor.ceilingTemp.value = 90
      for (let i = 0; i < 5; i++) editor.scheduleCeilingApply()

      // 去抖窗口内一次都不该发
      expect(countOf('AutoFan', 'SetNoiseCeiling')).toBe(0)

      await new Promise((r) => setTimeout(r, 600))
      await flushPromises()

      expect(countOf('AutoFan', 'SetNoiseCeiling')).toBe(1)
      // bug2 的可见症状就在这一行：下发成功后开关必须真的亮起来，不能等切页才变
      expect(editor.ceilingEnabled.value).toBe(true)

      wrapper.unmount()
    } finally {
      CONFIG.Fan.CeilingEnabled = false
      CONFIG.Fan.CeilingTempWallC = 88
    }
  })

  it('单飞：在途时再触发不排队，结束后用最新值补发一次', async () => {
    CONFIG.Fan.CeilingEnabled = true
    try {
      const wrapper = await mountEditor()

      editor.ceilingTemp.value = 90
      const first = editor.applyCeilingValues() // 故意不 await：让它在途
      editor.ceilingTemp.value = 92
      const second = editor.applyCeilingValues() // 撞在途 → 只记一笔"稍后再跑"

      await Promise.all([first, second])
      await flushPromises()

      expect(countOf('AutoFan', 'SetNoiseCeiling')).toBe(2)
      const args = calls.filter((c) => c.method === 'SetNoiseCeiling').map((c) => c.args)
      expect(args[0]![2]).toBe(90)
      // 补发的是最后一次改动，不是排队队列里的中间值
      expect(args[1]![2]).toBe(92)

      wrapper.unmount()
    } finally {
      CONFIG.Fan.CeilingEnabled = false
      CONFIG.Fan.CeilingTempWallC = 88
    }
  })

  it('开关之后强制重拉配置：否则 ceilingEnabled 停在旧值，开关灰着不动', async () => {
    // fetchConfig() 在配置已加载时直接 return，用它在下发后刷新等于没刷 ——
    // 后端已落盘 CeilingEnabled=true，前端的开关却还灰着，直到别处碰巧推了 config-changed。
    try {
      const wrapper = await mountEditor()
      const getConfigBefore = countOf('ConfigCtrl', 'GetConfig')

      expect(await editor.handleCeilingToggle(true)).toBe(true)

      expect(countOf('AutoFan', 'SetNoiseCeiling')).toBe(1)
      expect(countOf('ConfigCtrl', 'GetConfig')).toBeGreaterThan(getConfigBefore)
      expect(editor.ceilingEnabled.value).toBe(true)

      wrapper.unmount()
    } finally {
      CONFIG.Fan.CeilingEnabled = false
    }
  })

  it('封顶未启用时改滑块只记录参数，不悄悄打开封顶', async () => {
    CONFIG.Fan.CeilingEnabled = false
    try {
      const wrapper = await mountEditor()

      editor.ceilingRpm.value = 3600
      editor.ceilingTemp.value = 90
      await editor.applyCeilingValues()
      await flushPromises()

      expect(countOf('AutoFan', 'SetNoiseCeiling')).toBe(0)
      expect(countOf('AutoFan', 'SaveNoiseCeilingProfile')).toBe(1)
      expect(calls.find((c) => c.method === 'SaveNoiseCeilingProfile')?.args).toEqual([3600, 90])
      expect(CONFIG.Fan.CeilingEnabled).toBe(false)
      expect(CONFIG.Fan.RpmCap).toBe(3600)
      expect(CONFIG.Fan.CeilingTempWallC).toBe(90)
      expect(editor.ceilingEnabled.value).toBe(false)

      wrapper.unmount()
    } finally {
      CONFIG.Fan.CeilingEnabled = false
      CONFIG.Fan.RpmCap = 3500
      CONFIG.Fan.CeilingTempWallC = 88
    }
  })

  it('配置还没加载时，不用界面占位默认值写封顶参数', async () => {
    failOn = (ns, m) => ns === 'ConfigCtrl' && m === 'GetConfig'
    const wrapper = await mountEditor()

    expect(await editor.handleCeilingToggle(true)).toBe(false)
    expect(await editor.handleCeilingAutoApplyToggle(true)).toBe(false)
    editor.ceilingRpm.value = 4000
    editor.ceilingTemp.value = 90
    await editor.applyCeilingValues()

    expect(countOf('AutoFan', 'SetNoiseCeiling')).toBe(0)
    expect(countOf('AutoFan', 'SaveNoiseCeilingProfile')).toBe(0)
    expect(countOf('AutoFan', 'SetCeilingAutoApplyOnBoot')).toBe(0)

    wrapper.unmount()
  })

  it('启动时自动应用是独立意愿：只保存开关，不改变当前是否封顶', async () => {
    CONFIG.Fan.CeilingEnabled = false
    try {
      const wrapper = await mountEditor()

      expect(await editor.handleCeilingAutoApplyToggle(true)).toBe(true)
      await flushPromises()

      expect(countOf('AutoFan', 'SetCeilingAutoApplyOnBoot')).toBe(1)
      expect(calls.find((c) => c.method === 'SetCeilingAutoApplyOnBoot')?.args).toEqual([true])
      expect(editor.ceilingAutoApply.value).toBe(true)
      expect(CONFIG.Fan.CeilingAutoApplyOnBoot).toBe(true)
      expect(CONFIG.Fan.CeilingEnabled).toBe(false)
      expect(countOf('AutoFan', 'SetNoiseCeiling')).toBe(0)

      expect(await editor.handleCeilingAutoApplyToggle(false)).toBe(true)
      expect(editor.ceilingAutoApply.value).toBe(false)
      expect(CONFIG.Fan.CeilingAutoApplyOnBoot).toBe(false)

      wrapper.unmount()
    } finally {
      CONFIG.Fan.CeilingEnabled = false
      CONFIG.Fan.CeilingAutoApplyOnBoot = false
    }
  })

  it('开启启动时自动应用时，把还没落盘的滑块值一并记住', async () => {
    CONFIG.Fan.CeilingEnabled = false
    try {
      const wrapper = await mountEditor()

      editor.ceilingRpm.value = 3700
      editor.ceilingTemp.value = 86
      expect(await editor.handleCeilingAutoApplyToggle(true)).toBe(true)
      await flushPromises()

      const saveAt = calls.findIndex((c) => c.method === 'SaveNoiseCeilingProfile')
      const autoAt = calls.findIndex((c) => c.method === 'SetCeilingAutoApplyOnBoot')
      expect(saveAt).toBeGreaterThan(-1)
      expect(calls[saveAt]?.args).toEqual([3700, 86])
      expect(autoAt).toBeGreaterThan(saveAt)
      expect(CONFIG.Fan.RpmCap).toBe(3700)
      expect(CONFIG.Fan.CeilingTempWallC).toBe(86)
      expect(CONFIG.Fan.CeilingAutoApplyOnBoot).toBe(true)
      expect(CONFIG.Fan.CeilingEnabled).toBe(false)

      wrapper.unmount()
    } finally {
      CONFIG.Fan.CeilingEnabled = false
      CONFIG.Fan.CeilingAutoApplyOnBoot = false
      CONFIG.Fan.RpmCap = 3500
      CONFIG.Fan.CeilingTempWallC = 88
    }
  })

  it('封顶未生效时记录参数失败：滑块回到后端真实值', async () => {
    failOn = (ns, m) => ns === 'AutoFan' && m === 'SaveNoiseCeilingProfile'
    CONFIG.Fan.CeilingEnabled = false
    try {
      const wrapper = await mountEditor()

      editor.ceilingRpm.value = 4000
      editor.ceilingTemp.value = 92
      await editor.applyCeilingValues()
      await flushPromises()

      expect(editor.ceilingRpm.value).toBe(3500)
      expect(editor.ceilingTemp.value).toBe(88)
      expect(CONFIG.Fan.RpmCap).toBe(3500)

      wrapper.unmount()
    } finally {
      CONFIG.Fan.CeilingEnabled = false
      CONFIG.Fan.RpmCap = 3500
      CONFIG.Fan.CeilingTempWallC = 88
    }
  })

  it('封顶已生效时开启自动应用，未落盘的参数仍走 SetNoiseCeiling 下发', async () => {
    CONFIG.Fan.CeilingEnabled = true
    try {
      const wrapper = await mountEditor()

      editor.ceilingRpm.value = 3600
      expect(await editor.handleCeilingAutoApplyToggle(true)).toBe(true)
      await flushPromises()

      expect(countOf('AutoFan', 'SetNoiseCeiling')).toBe(1)
      expect(countOf('AutoFan', 'SaveNoiseCeilingProfile')).toBe(0)
      const setAt = calls.findIndex((c) => c.method === 'SetNoiseCeiling')
      const autoAt = calls.findIndex((c) => c.method === 'SetCeilingAutoApplyOnBoot')
      expect(autoAt).toBeGreaterThan(setAt)
      expect(CONFIG.Fan.CeilingEnabled).toBe(true)
      expect(CONFIG.Fan.RpmCap).toBe(3600)
      expect(CONFIG.Fan.CeilingAutoApplyOnBoot).toBe(true)

      wrapper.unmount()
    } finally {
      CONFIG.Fan.CeilingEnabled = false
      CONFIG.Fan.CeilingAutoApplyOnBoot = false
      CONFIG.Fan.RpmCap = 3500
      CONFIG.Fan.CeilingTempWallC = 88
    }
  })

  it('启动时自动应用保存失败：开关不能停在假的开启状态', async () => {
    failOn = (ns, m) => ns === 'AutoFan' && m === 'SetCeilingAutoApplyOnBoot'
    CONFIG.Fan.CeilingEnabled = false
    try {
      const wrapper = await mountEditor()

      expect(await editor.handleCeilingAutoApplyToggle(true)).toBe(false)
      await flushPromises()

      expect(editor.ceilingAutoApply.value).toBe(false)
      expect(CONFIG.Fan.CeilingAutoApplyOnBoot).toBe(false)

      wrapper.unmount()
    } finally {
      CONFIG.Fan.CeilingEnabled = false
      CONFIG.Fan.CeilingAutoApplyOnBoot = false
    }
  })
})

describe('曲线页「恢复默认」', () => {
  it('切页补存失败时，恢复共享配置中的原曲线并显示全局提示', async () => {
    const wrapper = await mountEditor()
    const config = useConfigStore()
    const previous = config.config!.Fan.CpuFanCurve
    const error = vi.spyOn(Message, 'error')
    failOn = (ns, method) => ns === 'ConfigCtrl' && method === 'SetConfig'
    try {
      editor.cpuPoints.value[0]!.speed += 100
      await flushPromises()
      wrapper.unmount()
      await flushPromises()
      expect(config.config!.Fan.CpuFanCurve).toBe(previous)
      expect(error).toHaveBeenCalledWith(expect.stringContaining('风扇曲线未保存'))
    } finally {
      error.mockRestore()
    }
  })

  it('键盘编辑节点时拒绝空转速与重叠温度，不保存无效节点', async () => {
    const wrapper = await mountEditor()
    editor.selectedIndex.value = 0
    editor.openEditModal()
    const { temp, speed } = editor.editForm
    editor.editForm.speed = Number.NaN
    expect(editor.onEditConfirm()).toBe(false)
    editor.editForm.speed = speed
    editor.editForm.temp = editor.cpuPoints.value[1]!.temp
    expect(editor.onEditConfirm()).toBe(false)
    expect(editor.showEdit.value).toBe(true)
    expect(editor.cpuPoints.value[0]).toEqual({ temp, speed })
    wrapper.unmount()
    await flushPromises()
    expect(savedConfigs).toHaveLength(0)
  })

  it('旧配置的低温节点在坐标轴内，打开不写盘，编辑后立即切页仍保存一次', async () => {
    CONFIG.Fan.CpuFanCurve = [
      { temp: 40, speed: 1800 },
      { temp: 80, speed: 4000 },
    ]
    const wrapper = await mountEditor()
    try {
      expect(editor.currentTempRange.value[0]).toBe(40)
      expect(editor.saveState.value).toBe('idle')
      editor.cpuPoints.value[0]!.speed = 1900
      await flushPromises()
      expect(editor.saveState.value).toBe('saving')
      expect(savedConfigs).toHaveLength(0)
    } finally {
      wrapper.unmount()
      CONFIG.Fan.CpuFanCurve = []
    }
    await flushPromises()
    expect(savedConfigs).toHaveLength(1)
    expect(savedConfigs[0]!.Fan).toMatchObject({
      CpuFanCurve: [
        { temp: 40, speed: 1900 },
        { temp: 80, speed: 4000 },
      ],
    })
  })

  it('复位 CPU/GPU 两条曲线并经既有存盘路径保存，Fan.Enabled 不被触碰', async () => {
    // 交还 EC 之后 Fan.Enabled 已是 false —— 恢复默认绝不能顺手改它：
    // AGENTS.md 风扇控制边界（关掉会停曲线服务交还 EC，那不是本按钮的职责）。
    // 这里把 Enabled 置 true 更狠：如果实现里误碰了开关，保存值会变 false 被抓到。
    CONFIG.Fan.Enabled = true
    CONFIG.Fan.CpuFanCurve = [{ temp: 50, speed: 5000 }]
    CONFIG.Fan.GpuFanCurve = [{ temp: 50, speed: 5000 }]
    const wrapper = await mountEditor()

    expect(editor.cpuPoints.value).toEqual([{ temp: 50, speed: 5000 }])

    editor.resetToDefaults()
    // 深度 watch 的防抖是 500ms，自动保存在那之后
    await new Promise((r) => setTimeout(r, 700))
    await flushPromises()

    const expectedCpu = [
      { temp: 60, speed: 1500 },
      { temp: 65, speed: 1800 },
      { temp: 70, speed: 2800 },
      { temp: 75, speed: 3200 },
      { temp: 80, speed: 3500 },
      { temp: 85, speed: 3600 },
      { temp: 90, speed: 4500 },
      { temp: 95, speed: 5800 },
    ]
    expect(editor.cpuPoints.value).toEqual(expectedCpu)
    expect(editor.gpuPoints.value[0]).toEqual({ temp: 60, speed: 1500 })

    expect(savedConfigs.length).toBeGreaterThanOrEqual(1)
    const fan = savedConfigs.at(-1)!.Fan as Record<string, unknown>
    expect(fan.CpuFanCurve).toEqual(expectedCpu)
    // 安全边界：恢复默认只动曲线，不动总开关
    expect(fan.Enabled).toBe(true)
    expect(fan.GpuFanCurve).toHaveLength(7)

    wrapper.unmount()
    // CONFIG 是模块级共享对象，别把脏值漏给后续用例
    CONFIG.Fan.Enabled = true
    CONFIG.Fan.CpuFanCurve = []
    CONFIG.Fan.GpuFanCurve = []
  })

  it('两处出厂值一致性：composable 默认曲线 == JiaoLongConfig.FanSection（AGENTS.md 红线）', async () => {
    // 「改完默认曲线要同步两处」是 AGENTS.md 风扇控制边界的硬约束，不同步会
    // 「打开页面先跳一下」。文本解析 C# 集合初始化器 —— 数值常量不会写错位置。
    const wrapper = await mountEditor()

    const serverSource = readFileSync(
      join(process.cwd(), '..', 'Server', 'Core', 'Models', 'JiaoLongConfig.cs'),
      'utf8',
    )
    const parseServerCurve = (prop: string): Array<{ temp: number; speed: number }> => {
      const m = serverSource.match(
        new RegExp(`List<FanPoint> ${prop}[^=]*= new\\(\\)\\s*\\{([\\s\\S]*?)\\n\\s*\\};`),
      )
      if (!m) throw new Error(`JiaoLongConfig.cs 里找不到 ${prop} 的集合初始化器`)
      const pairs = [...m[1]!.matchAll(/\{ temp = (\d+), speed = (\d+) \}/g)]
      if (pairs.length === 0) throw new Error(`${prop} 一条曲线点都没解析到`)
      return pairs.map((p) => ({ temp: Number(p[1]), speed: Number(p[2]) }))
    }

    expect(editor.cpuPoints.value).toEqual(parseServerCurve('CpuFanCurve'))
    expect(editor.gpuPoints.value).toEqual(parseServerCurve('GpuFanCurve'))

    wrapper.unmount()
  })
})
