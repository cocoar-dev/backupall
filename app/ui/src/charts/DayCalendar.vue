<script setup lang="ts">
import { CoarIcon, CoarTable } from '@cocoar/vue-ui';
import { computed } from 'vue';
import { count, duration, size, weekdays } from '../format';
import { type Day, failures, fullDay, monthName, weekday } from '../reports';
import ChartTip from './ChartTip.vue';
import { useMarks } from './marks';

const props = defineProps<{ days: Day[] }>();
const { active, events } = useMarks(() => props.days.length, 7);
const months = computed(() => [...Map.groupBy(props.days.map((day, index) => ({ day, index })), ({ day }) => day.date.slice(0, 7))]
  .map(([month, days]) => ({ month, days, before: weekday(days[0]!.day.date) })));
/** Below the row of the day. The heights are those of the styles. */
const place = (m: (typeof months.value)[number], index: number) => {
  const cell = m.before + index - m.days[0]!.index;
  return { at: ((cell % 7) + 0.5) / 7, top: `${48 + 26 * (Math.floor(cell / 7) + 1)}px` };
};
const state = (d: Day) => (d.failed ? 'failed' : d.ok ? 'ok' : 'none');
const rows = (d: Day) => [{ value: count(d.ok, 'Backup', 'Backups') }, ...(d.failed ? [{ value: failures(d.failed) }] : []), ...(d.ok ? [{ value: size(d.bytes), name: `in ${duration(d.seconds)}` }] : [])];
const shown = computed(() => props.days.filter((d) => d.ok || d.failed).reverse());
</script>

<template>
  <figure>
    <ul class="legend">
      <li><CoarIcon name="circle-check" size="s" class="good" />alles fertig</li><li><CoarIcon name="circle-x" size="s" class="wrong" />mit Fehler</li><li><CoarIcon name="minus" size="s" />kein Backup</li>
    </ul>
    <div class="months" role="group" aria-roledescription="Kalender" aria-label="Backups je Tag. Mit den Pfeiltasten von Tag zu Tag." v-bind="events">
      <section v-for="m in months" :key="m.month">
        <h3 aria-hidden="true">{{ monthName(m.month) }}</h3>
        <div class="days" aria-hidden="true">
          <b v-for="[, name] in weekdays" :key="name">{{ name }}</b>
          <span v-for="n in m.before" :key="-n" />
          <span v-for="{ day, index } in m.days" :key="index" class="day" :class="[state(day), { active: active === index }]" @pointerenter="active = index" @pointerdown="active = index">{{ Number(day.date.slice(8)) }}</span>
        </div>
        <div aria-live="polite"><ChartTip v-if="active !== null && m.days.some((d) => d.index === active)" v-bind="place(m, active)" :title="fullDay(days[active]!.date)" :rows="rows(days[active]!)" /></div>
      </section>
    </div>
    <details v-if="shown.length">
      <summary>Als Tabelle</summary>
      <div class="scroll long">
        <CoarTable compact variant="plain" aria-label="Backups je Tag">
          <thead><tr><th>Tag</th><th class="number">Backups</th><th class="number">Fehler</th><th class="number">Größe</th><th class="number">Dauer</th></tr></thead>
          <tbody><tr v-for="d in shown" :key="d.date"><td class="nowrap">{{ fullDay(d.date) }}</td><td class="number">{{ d.ok }}</td><td class="number">{{ d.failed }}</td><td class="number nowrap">{{ size(d.bytes) }}</td><td class="number nowrap">{{ d.ok ? duration(d.seconds) : '–' }}</td></tr></tbody>
        </CoarTable>
      </div>
    </details>
  </figure>
</template>

<style scoped>
.months { display: grid; grid-template-columns: repeat(auto-fill, minmax(min(190px, 100%), 1fr)); gap: 16px 24px; }
section { position: relative; max-width: 280px; }
h3 { margin: 0 0 4px; font-size: 13px; font-weight: 600; line-height: 20px; }
.days { display: grid; grid-template-columns: repeat(7, minmax(0, 1fr)); gap: 2px; line-height: 18px; text-align: center; font-size: 12px; font-variant-numeric: tabular-nums; }
b { font-weight: 400; color: var(--coar-text-neutral-tertiary); }
.day { padding: 3px 0; border-radius: 4px; color: var(--coar-text-neutral-tertiary); print-color-adjust: exact; }
.ok { background: var(--coar-background-semantic-success-subtle); color: var(--coar-text-semantic-success-bold); }
.failed { background: var(--status-failed); color: #fff; font-weight: 700; }
.active { outline: 2px solid var(--coar-focus-color); outline-offset: 1px; }
.long { max-height: 320px; overflow-y: auto; }
</style>
