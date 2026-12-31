<script setup lang="ts">
import { computed } from 'vue';
import BarChart from '../charts/BarChart.vue';
import { size } from '../format';
import { day, kinds, periods, type Report } from '../reports';

/** What all backups took, by kind of server, at the end of each day, week or month. */
const props = defineProps<{ report: Report }>();
const series = computed(() => kinds.filter((k, i) => i === 0 ? !props.report.days.some((d) => d.storage?.s3) || props.report.days.some((d) => d.storage?.postgres) : props.report.days.some((d) => d.storage?.[k.key])));
const bars = computed(() => periods(props.report.days).map(({ days, ...bar }) => {
  const last = days.findLast((d) => d.storage)?.storage;
  return { ...bar, values: series.value.map((k) => (last ? (last[k.key] ?? 0) : null)) };
}));
const guessed = computed(() => props.report.since !== null && props.report.days.some((d) => d.storage && d.date < props.report.since!));
</script>

<template>
  <BarChart label="Belegter Speicher" :bars="bars" :series="series" unit="bytes" :format="size" mark="last" />
  <p v-if="guessed" class="muted small">Vor dem {{ day(report.since!, { day: 'numeric', month: 'long', year: 'numeric' }) }} zählen nur Backups, die an diesem Tag noch da waren.</p>
</template>
