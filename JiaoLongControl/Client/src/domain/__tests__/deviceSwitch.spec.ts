import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, expect, it, vi } from 'vitest'
import { Message } from '@arco-design/web-vue'
import { LogoLight, ResultState, GPU, GPUMode } from '@/utils/bridge'
import Light from '@/pages/Settings/components/LogoLight.vue'
import Direct from '@/pages/Settings/components/GPUDirectConnection.vue'

vi.mock('@arco-design/web-vue', () => ({ Message: { error: vi.fn(), warning: vi.fn() } }))

const options = {
  global: {
    stubs: {
      ASwitch: {
        props: ['modelValue'],
        emits: ['change'],
        template: `<button class="switch" :aria-pressed="modelValue" @click="$emit('change', !modelValue)" />`,
      },
      IconCheck: true,
      IconClose: true,
    },
  },
}
const ok = { Success: true, Message: '' }
afterEach(() => {
  vi.restoreAllMocks()
  vi.clearAllMocks()
})

it('顶盖灯关闭是有效读数，命令被拒或写后状态未变时保留实测值', async () => {
  const read = vi.spyOn(LogoLight, 'Get').mockResolvedValue({ ...ok, Data: ResultState.OFF })
  const write = vi
    .spyOn(LogoLight, 'Set')
    .mockResolvedValueOnce({ Success: false, Message: '未写入' })
    .mockResolvedValue(ok)
  const wrapper = mount(Light, options)
  await flushPromises()
  const button = wrapper.get('.switch')
  expect(button.attributes('aria-pressed')).toBe('false')
  await button.trigger('click')
  await flushPromises()
  expect(Message.error).toHaveBeenCalledWith('未写入')
  expect(button.attributes('aria-pressed')).toBe('false')
  await button.trigger('click')
  await flushPromises()
  expect(write).toHaveBeenCalledWith(ResultState.ON)
  expect(read).toHaveBeenCalledTimes(2)
  expect(Message.warning).toHaveBeenCalled()
  expect(button.attributes('aria-pressed')).toBe('false')
  wrapper.unmount()
})

it('查询或写后回读失败时显示重试入口，不把失败当成关闭', async () => {
  vi.spyOn(LogoLight, 'Get')
    .mockResolvedValueOnce({ ...ok, Success: false, Data: ResultState.OFF })
    .mockResolvedValueOnce({ ...ok, Data: ResultState.ON })
    .mockRejectedValue(new Error('offline'))
  vi.spyOn(LogoLight, 'Set').mockResolvedValue(ok)
  const wrapper = mount(Light, options)
  await flushPromises()
  expect(wrapper.find('.switch').exists()).toBe(false)
  await wrapper.get('.btn-ghost').trigger('click')
  await flushPromises()
  expect(wrapper.get('.switch').attributes('aria-pressed')).toBe('true')
  await wrapper.get('.switch').trigger('click')
  await flushPromises()
  expect(wrapper.get('.btn-ghost').text()).toBe('重新读取')
  wrapper.unmount()
})

it('独显直连需重启，将开关标明为请求值', async () => {
  const read = vi.spyOn(GPU, 'Get').mockResolvedValue({ ...ok, Data: GPUMode.HybridMode })
  const write = vi.spyOn(GPU, 'Set').mockResolvedValue(ok)
  const wrapper = mount(Direct, options)
  await flushPromises()
  await wrapper.get('.switch').trigger('click')
  await flushPromises()
  expect(read).toHaveBeenCalledTimes(1)
  expect(write).toHaveBeenCalledWith(GPUMode.DiscreteMode)
  expect(wrapper.text()).toContain('重启电脑后生效')
  expect(wrapper.get('.switch').attributes('aria-pressed')).toBe('true')
  wrapper.unmount()
})
