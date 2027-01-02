<script setup lang="ts">
import { computed } from 'vue';
import { count, size } from '../format';
import { kinds, type StoredSource, total } from '../reports';

/** Every value is written beside its bar, so there is nothing left for a tooltip or a table. */
const props = defineProps<{ sources: StoredSource[]; top: number }>();
const shown = computed(() => props.sources.slice(0, props.top));
const rest = computed(() => props.sources.slice(props.top));
const largest = computed(() => Math.max(1, ...shown.value.map((s) => s.bytes)));
const present = computed(() => kinds.filter((k) => props.sources.some((s) => s.kind === k.key)));
const color = (s: StoredSource) => kinds.find((k) => k.key === s.kind)!.color;
</script>

<template>
  <figure>
    <ul v-if="present.length > 1" class="legend"><li v-for="k in present" :key="k.key"><i :style="{ background: k.color }" />{{ k.name }}</li></ul>
    <ol>
      <li v-for="s in shown" :key="`${s.server}/${s.database}`">
        <div class="name"><strong>{{ s.database }}</strong> <span class="muted small">{{ s.server }}, {{ count(s.count, 'Backup', 'Backups') }}</span></div>
        <div class="value">{{ size(s.bytes) }}</div>
        <div class="bar"><i :style="{ width: `${(s.bytes / largest) * 100}%`, background: color(s) }" /></div>
      </li>
    </ol>
    <p v-if="rest.length" class="muted small">{{ count(rest.length, 'weitere Quelle', 'weitere Quellen') }} mit zusammen {{ size(total(rest, (s) => s.bytes)) }}</p>
  </figure>
</template>

<style scoped>
ol { display: grid; gap: 10px; margin: 0; padding: 0; list-style: none; }
ol li { display: grid; grid-template-columns: minmax(0, 1fr) auto; gap: 3px 12px; }
.name { overflow-wrap: anywhere; }
.name strong { font-weight: 550; }
.value { font-variant-numeric: tabular-nums; }
.bar { grid-column: 1 / -1; }
.bar i { display: block; height: 8px; min-width: 2px; border-radius: 0 4px 4px 0; print-color-adjust: exact; }
</style>
