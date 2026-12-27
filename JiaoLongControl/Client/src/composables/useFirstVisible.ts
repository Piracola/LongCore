import { onBeforeUnmount, onMounted, ref, type Ref } from 'vue'

/** 只推迟首次渲染。滚出视口后保留图例选择和表格滚动位置。 */
export function useFirstVisible(target: Readonly<Ref<HTMLElement | null>>) {
  const visible = ref(typeof IntersectionObserver === 'undefined')
  let observer: IntersectionObserver | undefined

  onMounted(() => {
    if (visible.value || !target.value) return
    observer = new IntersectionObserver((entries) => {
      if (!entries.some((entry) => entry.isIntersecting)) return
      visible.value = true
      observer?.disconnect()
    })
    observer.observe(target.value)
  })
  onBeforeUnmount(() => observer?.disconnect())

  return visible
}
