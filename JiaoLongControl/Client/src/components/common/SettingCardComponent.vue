<script setup lang="ts">
defineProps<{
  title: string
  description?: string
}>()
</script>

<template>
  <div class="setting-row">
    <div>
      <h3>{{ title }}</h3>
      <p v-if="description" class="control-note">{{ description }}</p>
      <div v-else-if="$slots.description" class="control-note"><slot name="description" /></div>
    </div>
    <slot name="extra" />
  </div>
</template>
<style scoped lang="scss">
.setting-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 20px;
  border-top: 1px solid var(--hair);
  padding-block: 18px;
  min-height: 76px;
}
h3 {
  font-size: 16px;
  font-weight: 600;
}
.control-note {
  margin-top: 5px;
}
:deep(.seg-group) {
  display: flex;
  flex-wrap: wrap;
  background: var(--bg-inset);
  padding: 3px;
  border: 1px solid var(--hair);
  border-radius: var(--radius-lg);
  flex-shrink: 0;
}
:deep(.seg-opt) {
  padding: 7px 14px;
  border-radius: var(--radius-md);
  font-size: 14px;
  font-weight: 600;
  cursor: pointer;
}
:deep(.seg-opt:hover) {
  background: var(--color-overlay-strong);
}
:deep(.arco-switch) {
  flex-shrink: 0;
}
@media (max-width: 1050px) {
  .setting-row:has(.seg-group) {
    align-items: start;
    flex-direction: column;
    gap: 10px;
  }
}
</style>
