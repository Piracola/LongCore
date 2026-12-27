import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, expect, it, vi } from 'vitest'
import { h, nextTick, reactive, type Component } from 'vue'
import RightSide from '@/components/layout/RightSide.vue'
import TrendChart from '@/components/common/TrendChart.vue'
import { lazyPage } from '@/components/common/lazyView'
import CollapsibleSection from '@/components/common/CollapsibleSection.vue'

const pages = vi.hoisted(() => [] as Array<{ id: string; page: Component }>)
const state = reactive({ SwitchPages: 'settings' })
vi.mock('@/stores', () => ({
  default: () => ({
    get SwitchPages() {
      return state.SwitchPages
    },
    $state: state,
  }),
  HomeCardType: pages,
}))

const loadRenderer = vi.hoisted(() => vi.fn())
vi.mock('@/components/common/trendRenderer', () => {
  loadRenderer()
  return { default: () => h('canvas') }
})

afterEach(() => {
  document.getElementById('app-loader')?.remove()
  pages.length = 0
  state.SwitchPages = 'settings'
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

it('恢复上次页面时等首屏挂载再撤遮罩，只向宿主报告一次就绪', async () => {
  const postMessage = vi.fn()
  vi.stubGlobal('chrome', { webview: { postMessage } })
  const frames: FrameRequestCallback[] = []
  vi.stubGlobal('requestAnimationFrame', (callback: FrameRequestCallback) => frames.push(callback))
  const loader = document.createElement('div')
  loader.id = 'app-loader'
  document.body.appendChild(loader)

  let resolve!: (page: Component) => void
  const pending = new Promise<Component>((done) => {
    resolve = done
  })
  pages.push(
    { id: 'home', page: () => h('h1', '概览') },
    { id: 'settings', ...lazyPage(async () => ({ default: await pending })) },
  )
  const wrapper = mount(RightSide)
  expect(loader.isConnected).toBe(true)
  expect(frames).toHaveLength(0)

  resolve(() => h('h1', '系统设置'))
  await flushPromises()
  expect(wrapper.get('h1').text()).toBe('系统设置')
  expect(loader.isConnected).toBe(false)
  expect(postMessage).not.toHaveBeenCalled()
  frames.shift()!(0)
  frames.shift()!(16)
  expect(postMessage).toHaveBeenCalledExactlyOnceWith('frontend-ready')

  state.SwitchPages = 'home'
  await nextTick()
  expect(wrapper.get('h1').text()).toBe('概览')
  expect(frames).toHaveLength(0)
  wrapper.unmount()
})

it('页面分包超时后解除全屏遮罩，提供重新加载按钮', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
  document.body.innerHTML = '<div id="app-loader"></div>'
  pages.push({ id: 'settings', ...lazyPage(() => new Promise(() => {})) })
  const errorHandler = vi.fn()
  const wrapper = mount(RightSide, { global: { config: { errorHandler } } })
  await vi.advanceTimersByTimeAsync(10_000)
  expect(errorHandler).toHaveBeenCalledOnce()
  expect(document.getElementById('app-loader')).toBeNull()
  expect(wrapper.get('[role="alert"] button').text()).toBe('重新加载界面')
  wrapper.unmount()
})

it('预取复用同一个分包请求，直到实际导航才执行页面 setup', async () => {
  const setup = vi.fn(() => () => h('h1', '系统设置'))
  const load = vi.fn(async () => ({ default: { setup } }))
  const { page, preload } = lazyPage(load)
  expect(load).not.toHaveBeenCalled()
  preload()
  preload()
  await flushPromises()
  expect(load).toHaveBeenCalledOnce()
  expect(setup).not.toHaveBeenCalled()
  pages.push({ id: 'settings', page })
  const wrapper = mount(RightSide)
  await flushPromises()
  expect(wrapper.get('h1').text()).toBe('系统设置')
  expect(load).toHaveBeenCalledOnce()
  expect(setup).toHaveBeenCalledOnce()
  wrapper.unmount()
})

it('分包预取失败后，点击导航仍可重试', async () => {
  const load = vi.fn(async () => ({ default: () => h('h1', '系统设置') }))
  load.mockRejectedValueOnce(new Error('预取失败'))
  const { page, preload } = lazyPage(load)
  preload()
  await flushPromises()
  pages.push({ id: 'settings', page })
  const wrapper = mount(RightSide)
  await flushPromises()
  expect(load).toHaveBeenCalledTimes(2)
  expect(wrapper.get('h1').text()).toBe('系统设置')
  wrapper.unmount()
})

it('预取挂起时释放超时请求，后续导航可重新加载', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
  const load = vi.fn(async () => ({ default: () => h('h1', '系统设置') }))
  load.mockImplementationOnce(() => new Promise(() => {}))
  const { page, preload } = lazyPage(load)
  preload()
  await vi.advanceTimersByTimeAsync(10_000)
  pages.push({ id: 'settings', page })
  const wrapper = mount(RightSide)
  await flushPromises()
  expect(load).toHaveBeenCalledTimes(2)
  expect(wrapper.get('h1').text()).toBe('系统设置')
  wrapper.unmount()
})

it('快速切走后，延迟到达的分包不挂载旧页', async () => {
  let resolve!: () => void
  const gate = new Promise<void>((done) => {
    resolve = done
  })
  const setup = vi.fn(() => () => h('h1', '系统设置'))
  const { page, preload } = lazyPage(async () => {
    await gate
    return { default: { setup } }
  })
  pages.push({ id: 'home', page: () => h('h1', '概览') }, { id: 'settings', page })
  preload()
  const wrapper = mount(RightSide)
  state.SwitchPages = 'home'
  await nextTick()
  resolve()
  await flushPromises()
  expect(setup).not.toHaveBeenCalled()
  expect(wrapper.get('h1').text()).toBe('概览')
  wrapper.unmount()
})

function observeChart() {
  let notify!: (visible: boolean) => void
  const disconnect = vi.fn()
  vi.stubGlobal(
    'IntersectionObserver',
    class {
      constructor(callback: (entries: { isIntersecting: boolean }[]) => void) {
        notify = (isIntersecting) => callback([{ isIntersecting }])
      }
      observe() {}
      disconnect = disconnect
    },
  )
  const series = { key: 'cpu', label: 'CPU', color: '#ffffff', unit: '°C' }
  const wrapper = mount(TrendChart, {
    props: { times: ['10:00:00'], series: [{ ...series, data: [0] }] },
  })
  return { wrapper, notify, disconnect, series }
}

it('趋势图进入视口且有有效样本才加载引擎，首个读数为 0 也能绘图', async () => {
  const { wrapper, notify, disconnect, series } = observeChart()
  notify(false)
  await vi.dynamicImportSettled()
  expect(loadRenderer).not.toHaveBeenCalled()
  await wrapper.setProps({ series: [{ ...series, data: [null] }] })
  notify(true)
  await nextTick()
  await vi.dynamicImportSettled()
  expect(loadRenderer).not.toHaveBeenCalled()
  expect(disconnect).toHaveBeenCalledOnce()
  await wrapper.setProps({ series: [{ ...series, data: [0] }] })
  await vi.dynamicImportSettled()
  expect(loadRenderer).toHaveBeenCalledOnce()
  expect(wrapper.find('canvas').exists()).toBe(true)
  await wrapper.get('.legend-item').trigger('click')
  notify(false)
  notify(true)
  await nextTick()
  expect(wrapper.get('.legend-item').attributes('aria-pressed')).toBe('false')
  wrapper.unmount()
})

it('趋势图仍在屏外就切走时释放观察器', () => {
  const { wrapper, disconnect } = observeChart()
  wrapper.unmount()
  expect(disconnect).toHaveBeenCalledOnce()
})

it('首屏温度图跳过视口检测，仍等待有效样本', async () => {
  const observer = vi.fn()
  vi.stubGlobal('IntersectionObserver', observer)
  const wrapper = mount(TrendChart, {
    props: {
      eager: true,
      times: ['10:00:00'],
      series: [{ key: 'cpu', label: 'CPU', color: '#ffffff', unit: '°C', data: [null] }],
    },
  })
  await flushPromises()
  expect(observer).not.toHaveBeenCalled()
  expect(wrapper.find('.trend-empty').exists()).toBe(true)
  wrapper.unmount()
})

it('折叠区先显示状态摘要，首次展开后保留输入内容', async () => {
  const wrapper = mount(CollapsibleSection, {
    props: { title: '逐核 CO / OC', summary: '待应用' },
    slots: { default: () => h('input') },
  })
  const button = wrapper.get('button')
  expect(button.text()).toContain('待应用')
  expect(wrapper.find('input').exists()).toBe(false)
  expect(wrapper.get('.body').attributes('id')).toBe(button.attributes('aria-controls'))
  await button.trigger('click')
  const input = wrapper.get('input')
  await input.setValue('12')
  await button.trigger('click')
  expect(button.attributes('aria-expanded')).toBe('false')
  await button.trigger('click')
  expect(wrapper.get('input').element).toBe(input.element)
  expect(input.element.value).toBe('12')
  wrapper.unmount()
})
