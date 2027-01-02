<script setup lang="ts">
import { CoarButton, CoarLink, CoarNotice, CoarSegmentedControl, CoarSpinner } from '@cocoar/vue-ui';
import { computed, ref, watch } from 'vue';
import BarChart from '../charts/BarChart.vue';
import DayCalendar from '../charts/DayCalendar.vue';
import SourceBars from '../charts/SourceBars.vue';
import '../charts/reports.css';
import { count, duration, number, size } from '../format';
import { csvOf, type Day, growth, loadReport, percent, periods, type Report, stored, total } from '../reports';
import ProblemList from './ProblemList.vue';
import StorageChart from './StorageChart.vue';

const ranges = [{ value: 7, label: '7 Tage' }, { value: 30, label: '30 Tage' }, { value: 90, label: '90 Tage' }, { value: 365, label: '1 Jahr' }];
const range = ref(30);
const report = ref<Report | null>(null);
const loading = ref(false);
const error = ref('');
watch(range, async (days) => {
  loading.value = true;
  try {
    const loaded = await loadReport(`days=${days}`);
    if (days === range.value) { report.value = loaded; error.value = ''; }
  } catch (e) { error.value = (e as Error).message; }
  loading.value = false;
}, { immediate: true });

const days = computed(() => report.value!.days);
const ok = computed(() => total(days.value, (d) => d.ok));
const failed = computed(() => total(days.value, (d) => d.failed));
const empty = computed(() => !ok.value && !failed.value && !report.value!.sources.length);
const per = computed(() => (days.value.length <= 31 ? '' : days.value.length <= 100 ? ', im Schnitt der Woche' : ', im Schnitt des Monats'));
const daily = (value: (d: Day) => number) => periods(days.value).map(({ days: inside, ...bar }) => ({ ...bar, values: [total(inside, value) / inside.length] }));
const one = [{ name: 'pro Tag', color: 'var(--series-1)' }];
/** The last month that is over, when there was one already. */
const month = computed(() => report.value!.months[1] ?? report.value!.months[0]);
</script>

<template>
  <div class="page">
    <div class="row">
      <h1 class="grow">Berichte</h1>
      <template v-if="report && !empty">
        <CoarLink :href="csvOf(`days=${range}`)" download class="no-print">Läufe als CSV</CoarLink>
        <CoarButton variant="secondary" icon-start="calendar-clock" class="no-print" :to="{ name: 'reports', params: { month } }">Monatsbericht</CoarButton>
      </template>
    </div>
    <CoarNotice v-if="error" variant="error">{{ error }}</CoarNotice>
    <CoarSpinner v-if="!report && loading" />
    <section v-else-if="report && empty" class="panel nothing tight"><h2>Noch keine Zahlen</h2><p class="muted">Berichte entstehen aus den Läufen und den Backups. Nach dem ersten Backup steht hier etwas.</p></section>
    <template v-else-if="report">
      <CoarSegmentedControl v-model="range" :options="ranges" aria-label="Zeitraum" class="no-print range" />
      <div class="stack" :class="{ loading }">
        <dl class="panel figures">
          <div><dt>Erfolgsquote</dt><dd class="big">{{ ok + failed ? percent(ok, ok + failed) : '–' }}</dd><dd class="muted small">{{ failed ? `${number(failed)} von ${number(ok + failed)} gescheitert` : 'kein Fehler' }}</dd></div>
          <div><dt>Backups</dt><dd class="big">{{ number(ok) }}</dd><dd class="muted small">in {{ count(days.length, 'Tag', 'Tagen') }}</dd></div>
          <div><dt>Gesichert</dt><dd class="big">{{ size(total(days, (d) => d.bytes)) }}</dd><dd class="muted small">verschlüsselt geschrieben</dd></div>
          <div><dt>Belegt</dt><dd class="big">{{ size(stored(days.at(-1)!) ?? 0) }}</dd><dd class="muted small">{{ growth(report.perWeek, size) || 'von allen Backups zusammen' }}</dd></div>
        </dl>
        <div class="panels">
          <section class="panel" aria-label="Belegter Speicher"><header><h2>Belegter Speicher</h2></header><div class="panel-body"><StorageChart :report="report" /></div></section>
          <section class="panel" aria-label="Größte Quellen"><header><h2>Größte Quellen</h2></header><div class="panel-body"><SourceBars v-if="report.sources.length" :sources="report.sources" :top="6" /><p v-else class="muted">Zurzeit gibt es kein Backup.</p></div></section>
          <section class="panel" aria-label="Dauer pro Tag"><header><h2>Dauer pro Tag<span class="per">{{ per }}</span></h2></header><div class="panel-body"><BarChart label="Dauer der Backups pro Tag" :bars="daily((d) => d.seconds)" :series="one" unit="seconds" :format="(s) => (s ? duration(s) : '0 s')" mark="highest" /></div></section>
          <section class="panel" aria-label="Menge pro Tag"><header><h2>Menge pro Tag<span class="per">{{ per }}</span></h2></header><div class="panel-body"><BarChart label="Gesicherte Menge pro Tag" :bars="daily((d) => Math.round(d.bytes))" :series="one" unit="bytes" :format="(b) => size(Math.round(b))" mark="highest" /></div></section>
        </div>
        <div :class="days.length > 31 ? 'stack' : 'panels'">
          <section class="panel" aria-label="Tage"><header><h2>Tage</h2></header><div class="panel-body"><DayCalendar :days="days" /></div></section>
          <section v-if="report.problems.length" class="panel" aria-label="Fehler"><header><h2>Fehler</h2></header><ProblemList :problems="report.problems" /></section>
        </div>
      </div>
    </template>
  </div>
</template>

<style scoped>
.nothing { padding: 32px; }
.range { justify-self: start; }
.stack { grid-template-columns: minmax(0, 1fr); gap: 20px; }
.loading { opacity: 0.6; }
.per { font-weight: 400; color: var(--coar-text-neutral-secondary); }
</style>
