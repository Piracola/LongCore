import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, expect, it, vi } from 'vitest'
import { h, nextTick, reactive, type Component } from 'vue'
import RightSide from '@/components/layout/RightSide.vue'
import TrendChart from '@/components/common/TrendChart.vue'
import { lazyView } from '@/components/common/lazyView'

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
    { id: 'settings', page: lazyView(async () => ({ default: await pending })) },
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
  pages.push({ id: 'settings', page: lazyView(() => new Promise(() => {})) })
  const errorHandler = vi.fn()
  const wrapper = mount(RightSide, { global: { config: { errorHandler } } })
  await vi.advanceTimersByTimeAsync(10_000)
  expect(errorHandler).toHaveBeenCalledOnce()
  expect(document.getElementById('app-loader')).toBeNull()
  expect(wrapper.get('[role="alert"] button').text()).toBe('重新加载界面')
  wrapper.unmount()
})

it('没有有效样本时跳过图表引擎，首个有效读数为 0 也能绘图', async () => {
  const series = { key: 'cpu', label: 'CPU', color: '#ffffff', unit: '°C' }
  const wrapper = mount(TrendChart, {
    props: { times: ['10:00:00'], series: [{ ...series, data: [null] }] },
  })
  await flushPromises()
  expect(loadRenderer).not.toHaveBeenCalled()
  await wrapper.setProps({ series: [{ ...series, data: [0] }] })
  await vi.dynamicImportSettled()
  expect(loadRenderer).toHaveBeenCalledOnce()
  expect(wrapper.find('canvas').exists()).toBe(true)
  wrapper.unmount()
})
