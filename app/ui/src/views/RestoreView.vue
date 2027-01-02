<script setup lang="ts">
import { CoarButton, CoarFormField, CoarNotice, CoarSegmentedControl, CoarSelect, CoarSpinner } from '@cocoar/vue-ui';
import { computed, ref, watch } from 'vue';
import { type LocationQueryRaw, useRoute, useRouter } from 'vue-router';
import { type Backup, call, download, overview } from '../api';
import '../charts/reports.css';
import BucketFiles, { type Picked } from '../components/BucketFiles.vue';
import BucketTarget from '../components/BucketTarget.vue';
import RestoreRuns from '../components/RestoreRuns.vue';
import RestoreTarget from '../components/RestoreTarget.vue';
import StatePicker from '../components/StatePicker.vue';
import { count, size, when } from '../format';
import { total } from '../reports';

/** The address says where somebody is, so that going back, loading again and links from other pages work. */
const route = useRoute();
const router = useRouter();
const list = (name: string) => [route.query[name] ?? []].flat().filter((v): v is string => !!v);
const ids = computed(() => list('stand'));
const runs = computed(() => list('lauf').map(Number).filter(Boolean));
const go = (query: LocationQueryRaw, replace = false) => router[replace ? 'replace' : 'push']({ name: 'restore', query });

/** Everything that has backups, also what is no longer set up: a restore needs it most. */
type Choice = { key: string; serverKey: string; database: string; server: string; kind: 'postgres' | 's3' };
const choice = (serverKey: string, database: string, server: string, kind: Choice['kind']): Choice => ({ key: `${serverKey}/${database}`, serverKey, database, server, kind });
const choices = computed(() => [
  ...overview.value!.servers.flatMap((s) => s.databases.filter((d) => d.backups).map((d) => choice(s.key, d.name, s.name, s.kind))),
  ...overview.value!.orphans.map((o) => choice(o.serverKey, o.database, o.serverName, o.last.bucket ? 's3' : 'postgres')),
]);
const keyOf = (id: string) => { const [serverKey, folder] = id.split('/'); return `${serverKey}/${decodeURIComponent(folder ?? '')}`; };
const keys = computed(() => (ids.value.length ? [...new Set(ids.value.map(keyOf))] : list('quelle').slice(0, 1)));
const source = computed(() => choices.value.find((c) => c.key === keys.value[0]));
const both = computed(() => new Set(choices.value.map((c) => c.kind)).size > 1);
const wanted = ref<Choice['kind']>(choices.value[0]?.kind ?? 'postgres');
watch(source, (s) => { if (s) wanted.value = s.kind; }, { immediate: true });
const options = computed(() => choices.value.filter((c) => c.kind === wanted.value).map((c) => ({ value: c.key, label: `${c.database} (${c.server})` })));
const word = computed(() => (wanted.value === 's3' ? 'Bucket' : 'Datenbank'));
function choose(kind: string) { wanted.value = kind as Choice['kind']; go({}, true); }

const states = ref<Backup[] | null>(null);
const problem = ref('');
let asked = 0;
watch(() => keys.value.join('\n'), async () => {
  const mine = ++asked;
  states.value = null;
  problem.value = '';
  try {
    const found = await Promise.all(keys.value.map((key) => { const at = key.indexOf('/'); return call<Backup[]>('GET', `/backups?server=${encodeURIComponent(key.slice(0, at))}&database=${encodeURIComponent(key.slice(at + 1))}`); }));
    if (mine === asked) states.value = found.flat();
  } catch (e) { if (mine === asked) problem.value = (e as Error).message; }
}, { immediate: true });
/** Without a choice it is the newest. */
const backups = computed(() => (ids.value.length ? ids.value.flatMap((id) => states.value?.find((s) => s.id === id) ?? []) : (states.value ?? []).slice(0, 1)));
const lost = computed(() => states.value !== null && backups.value.length < ids.value.length);
const backup = computed(() => backups.value[0]);
const step = computed(() => (runs.value.length ? 3 : route.query.schritt === 'ziel' && backups.value.length && !lost.value ? 2 : 1));
const title = computed(() => (step.value === 1 || !backup.value ? 'Wiederherstellen' : backups.value.length > 1 ? `${backups.value.length} Datenbanken wiederherstellen` : `${backup.value.database} wiederherstellen`));

const picked = ref<Picked>(new Map());
watch(() => backup.value?.id, () => (picked.value = new Map()));
const files = computed(() => [...picked.value.keys()]);
const what = computed(() => {
  const all = [...picked.value.values()];
  const { objects, size: bytes } = all.length ? { objects: total(all, (p) => p.objects), size: total(all, (p) => p.size) } : backup.value!.bucket!;
  return `${all.length ? '' : 'Alles, '}${count(objects, 'Datei', 'Dateien')}, ${size(bytes)}`;
});
const zip = () => download(`/api/bucket/zip?id=${encodeURIComponent(backup.value!.id)}${files.value.map((k) => `&select=${encodeURIComponent(k)}`).join('')}`);

const stand = computed(() => backups.value.map((b) => b.id));
const toTarget = () => go({ stand: stand.value, schritt: 'ziel' });
/** Several at once were chosen among the sources. */
const back = () => (stand.value.length > 1 ? router.push({ name: 'databases' }) : go({ stand: stand.value }));
const started = (lauf: number[]) => go({ stand: stand.value, lauf });
</script>

<template>
  <div class="page">
    <div class="tight"><h1>{{ title }}</h1><p v-if="step > 1 && backups.length === 1" class="muted">Stand von {{ when(backup!.createdAt) }}</p></div>
    <ol class="steps" aria-label="Schritte"><li v-for="(name, i) in ['Was und welcher Stand', 'Wohin', 'Einspielen']" :key="name" :aria-current="step === i + 1 ? 'step' : undefined">{{ i + 1 }}. {{ name }}</li></ol>
    <CoarNotice v-if="problem" variant="error">{{ problem }}</CoarNotice>

    <RestoreRuns v-if="step === 3 && (states || problem)" :ids="runs" :backups="backups" @again="toTarget" @another="go({})" />
    <p v-else-if="!choices.length" class="muted">Es gibt noch kein Backup, das sich wiederherstellen ließe.</p>
    <template v-else-if="step === 1 && route.query.schritt === 'ziel' && !states && !problem"><CoarSpinner /></template>
    <template v-else-if="step === 1">
      <CoarNotice v-if="lost" variant="warning">Den gewählten Stand gibt es nicht mehr. Bitte einen anderen wählen.</CoarNotice>
      <CoarSegmentedControl v-if="both" :model-value="wanted" class="kind" :options="[{ value: 'postgres', label: 'PostgreSQL' }, { value: 's3', label: 'S3-Dateien' }]" aria-label="Art" @update:model-value="choose" />
      <section class="panel" :aria-label="word">
        <header><h2>{{ word }}</h2></header>
        <div class="panel-body"><CoarFormField class="source" :label="word"><CoarSelect :model-value="source?.kind === wanted ? source.key : null" :options="options" placeholder="Auswählen" searchable @update:model-value="(key: string | null) => go(key ? { quelle: key } : {}, true)" /></CoarFormField><p v-if="wanted === 'postgres'" class="muted small">Mehrere auf einmal: unter „Quellen“ ankreuzen.</p></div>
      </section>
      <template v-if="source && source.kind === wanted">
        <section class="panel" aria-label="Stand">
          <header class="row"><h2 class="grow">Stand</h2><span class="muted small">Einen Punkt anklicken</span></header>
          <div class="panel-body"><CoarSpinner v-if="!states && !problem" /><StatePicker v-else-if="states?.length" :model-value="backup?.id ?? ''" :states="states.filter((s) => `${s.serverKey}/${s.database}` === source!.key)" @update:model-value="(id: string) => go({ stand: id }, true)" /></div>
        </section>
        <section v-if="backup?.bucket" class="panel" aria-label="Dateien">
          <header class="row"><h2 class="grow">Dateien</h2><CoarButton v-if="picked.size" variant="ghost" size="s" @click="picked = new Map()">Auswahl aufheben</CoarButton></header>
          <div class="panel-body"><BucketFiles :key="source.key" v-model="picked" :backup="backup" /></div>
        </section>
        <div v-if="backup" class="row end">
          <strong v-if="backup.bucket" class="grow">{{ what }}</strong><span v-else class="grow" />
          <CoarButton v-if="backup.bucket" variant="secondary" icon-start="download" @click="zip">Als ZIP</CoarButton>
          <CoarButton :icon-start="backup.bucket ? 'archive-restore' : undefined" :disabled="!!backup.bucket && !overview!.servers.some((s) => s.kind === 's3')" @click="toTarget">{{ backup.bucket ? 'In einen Bucket zurücklegen' : 'Weiter' }}</CoarButton>
        </div>
      </template>
    </template>
    <BucketTarget v-else-if="backup!.bucket" :key="stand.join()" :backup="backup!" :keys="files" :what="what" @back="back" @started="started" />
    <RestoreTarget v-else :key="`t${stand.join()}`" :backups="backups" @back="back" @started="started" />
  </div>
</template>

<style scoped>
.steps { display: flex; flex-wrap: wrap; gap: 6px 20px; margin: 0; padding: 0; list-style: none; font-size: 13px; color: var(--coar-text-neutral-tertiary); }
.steps [aria-current] { font-weight: 600; color: var(--series-1); }
.kind { justify-self: start; }
.panel > header { border-bottom: 1px solid var(--coar-border-neutral-tertiary); }
.panel-body { padding-top: 16px; }
.source { max-width: 480px; }
strong { font-weight: 600; }
</style>
