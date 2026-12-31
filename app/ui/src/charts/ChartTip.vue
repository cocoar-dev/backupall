<script setup lang="ts">
/**
 * Stays inside the chart: at its left edge it hangs to the right of the mark, at the right edge to the left. The element
 * around it is there all the time and live, so that a screen reader reads what the arrow keys choose.
 */
defineProps<{ at: number; top: string; title: string; rows: { value: string; name?: string; color?: string }[] }>();
</script>

<template>
  <div class="tip" :style="{ left: `${at * 100}%`, transform: `translateX(${-at * 100}%)`, top }">
    <div class="title">{{ title }}</div>
    <div v-for="row in rows" :key="row.value + row.name" class="line"><i v-if="row.color" :style="{ background: row.color }" /><strong>{{ row.value }}</strong><span v-if="row.name">{{ row.name }}</span></div>
  </div>
</template>

<style scoped>
.tip { position: absolute; z-index: 2; pointer-events: none; width: max-content; max-width: min(280px, 100%); box-sizing: border-box; padding: 7px 10px; font-size: 12.5px; line-height: 1.45; background: var(--coar-background-neutral-primary); border: 1px solid var(--coar-border-neutral-secondary); border-radius: 6px; box-shadow: 0 6px 18px rgb(0 0 0 / 18%); }
.title { color: var(--coar-text-neutral-secondary); }
.line { display: flex; align-items: center; gap: 6px; overflow-wrap: anywhere; }
.line strong { font-weight: 600; }
.line span { color: var(--coar-text-neutral-secondary); }
i { flex: none; width: 12px; height: 3px; border-radius: 2px; }
</style>
