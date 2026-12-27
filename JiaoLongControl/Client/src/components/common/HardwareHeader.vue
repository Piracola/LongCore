<script setup lang="ts">
defineProps<{
  image: string
  title: string
  detail?: string
  metrics: {
    label: string
    value: string | number | null | undefined
    unit?: string
    stale?: boolean
  }[]
}>()
</script>

<template>
  <section class="hardware-header" :aria-label="title">
    <span v-for="i in 4" :key="i" class="screw" aria-hidden="true" />
    <img :src="image" alt="" draggable="false" decoding="async" />
    <div class="identity">
      <h2>{{ title }}</h2>
      <p v-if="detail">{{ detail }}</p>
    </div>
    <dl>
      <div v-for="metric in metrics" :key="metric.label">
        <dt>{{ metric.label }}<span v-if="metric.stale"> · 过期</span></dt>
        <dd>
          {{ metric.value ?? '—' }}<small v-if="metric.unit">{{ metric.unit }}</small>
        </dd>
      </div>
    </dl>
  </section>
</template>

<style scoped lang="scss">
.hardware-header {
  position: relative;
  display: grid;
  grid-template-columns: 15% minmax(0, 1fr) 54%;
  align-items: center;
  gap: 16px;
  border-radius: 14px;
  padding: 12px 28px;
  min-height: 128px;
  color: #fffaf0;
  font-variant-numeric: tabular-nums;
  background: var(--instrument-surface);
  border: 1px solid #15161a;
  box-shadow: var(--instrument-edge);
  text-shadow: 0 1px 2px #16171a;
}
img {
  display: block;
  width: 100%;
  height: clamp(100px, 8vw, 132px);
  object-fit: contain;
}
h2 {
  font-size: clamp(20px, 1.75vw, 28px);
  font-weight: 700;
  line-height: 1.22;
  overflow-wrap: anywhere;
}
p,
dt {
  font-size: clamp(14px, 1.1vw, 17px);
  color: #e1e4ec;
}
p {
  margin-top: 6px;
}
dl {
  display: grid;
  grid-auto-flow: column;
  grid-auto-columns: 1fr;
}
dl > div {
  text-align: center;
  border-left: 1px solid #ffffff40;
  padding: 0 6px;
  align-content: center;
}
dt span {
  color: #ffbc82;
}
dd {
  font-size: clamp(20px, 2.12vw, 34px);
  font-weight: 750;
  line-height: 1.25;
  margin-top: 5px;
}
small {
  font-size: 0.6em;
  margin-left: 0.23em;
}
@media (max-width: 950px) {
  .hardware-header {
    grid-template-columns: 22% 1fr;
    padding: 14px 26px;
  }
  img {
    grid-row: span 2;
    height: 105px;
  }
  p {
    margin-top: 2px;
  }
  dl > div:first-child {
    border: none;
  }
}
</style>
