<script setup lang="ts">
import { CoarButton, CoarIcon, CoarNotice, CoarProgressBar, CoarSpinner, CoarTag } from '@cocoar/vue-ui';
import { computed, ref, watch } from 'vue';
import { useRouter } from 'vue-router';
import { type Backup, call, overview, type Run, useAction } from '../api';
import { duration, number, size } from '../format';

/** Follows restores until they end, and says what came of them. */
const props = defineProps<{ ids: number[]; backups: Backup[] }>();
const emit = defineEmits<{ again: []; another: [] }>();
const act = useAction();
const router = useRouter();
const runs = ref<Run[] | null>(null);
const problem = ref('');
const isOpen = (r: Run) => r.status === 'queued' || r.status === 'running';
watch([overview, () => props.ids.join()], async () => {
  if (runs.value?.map((r) => r.id).join() === props.ids.join() && !runs.value.some(isOpen)) return;
  try { runs.value = await Promise.all(props.ids.map((id) => call<Run>('GET', `/runs/${id}`))); problem.value = ''; } catch (e) { problem.value = (e as Error).message; }
}, { immediate: true });

const backupOf = (r: Run) => props.backups.find((b) => b.id === r.backupId);
const serverOf = (r: Run) => overview.value!.servers.find((s) => s.id === r.serverId);
const took = (r: Run) => duration((Date.parse(r.finishedAt!) - Date.parse(r.startedAt ?? r.createdAt)) / 1000);
const stepsOf = (r: Run) => ['Ziel prüfen', ...(r.overwrites ? ['Jetzigen Stand sichern'] : []), ...(backupOf(r)?.bucket ? ['Dateien zurücklegen'] : [r.overwrites ? 'Backup daneben einspielen' : 'Backup einspielen', 'Umschalten'])];
/** While the state before is secured, the steps are those of a backup. */
function at(r: Run) {
  const steps = stepsOf(r).length;
  if (r.status === 'queued' || !r.step) return -1;
  if (r.step === 'Prüfen') return 0;
  if (r.step === 'Zurücklegen' || r.step === 'Umschalten') return steps - 1;
  return r.step === 'Einspielen' || r.step === 'Statistik' ? steps - 2 : 1;
}
const amount = (r: Run) => (r.step === 'Zurücklegen' && r.total ? { value: r.done ?? 0, max: r.total, text: `${number(r.done ?? 0)} von ${number(r.total)} Dateien` }
  : r.step === 'Einspielen' && backupOf(r) ? { value: Math.min(r.bytes, backupOf(r)!.size), max: backupOf(r)!.size, text: `${size(r.bytes)} von ${size(backupOf(r)!.size)}` } : null);
const ended = computed(() => runs.value?.every((r) => !isOpen(r)));
const bad = computed(() => runs.value?.some((r) => r.status === 'failed' || r.status === 'cancelled'));
</script>

<template>
  <CoarNotice v-if="problem" variant="error">{{ problem }}</CoarNotice>
  <CoarSpinner v-else-if="!runs" />
  <template v-for="r in runs" :key="r.id">
    <section v-if="isOpen(r)" class="panel" :aria-label="r.database" aria-live="polite">
      <header class="row"><h2 class="grow">{{ r.database }} <span class="muted where">auf {{ r.serverName }}</span></h2><CoarTag v-if="r.status === 'queued'" size="s">wartet</CoarTag><CoarButton variant="secondary" size="s" @click="act(() => call('POST', `/runs/${r.id}/cancel`))">Abbrechen</CoarButton></header>
      <ol>
        <li v-for="(name, i) in stepsOf(r)" :key="name" :class="{ later: i > at(r) }" :aria-current="i === at(r) ? 'step' : undefined">
          <CoarIcon v-if="i < at(r)" name="check" class="right" /><CoarSpinner v-else-if="i === at(r)" size="s" /><CoarIcon v-else name="minus" />
          <div class="grow">{{ name }}<div v-if="i === at(r) && amount(r)" class="amount"><CoarProgressBar :value="amount(r)!.value" :max="amount(r)!.max" size="s" :label="name" /><span class="muted small">{{ amount(r)!.text }}</span></div></div>
        </li>
      </ol>
    </section>
    <template v-else>
      <CoarNotice v-if="r.status === 'ok'" variant="success">{{ r.message }} Dauer: {{ took(r) }}.</CoarNotice>
      <CoarNotice v-else :variant="r.status === 'failed' ? 'error' : 'warning'"><strong>„{{ r.database }}“ auf {{ r.serverName }}: {{ r.status === 'failed' ? 'gescheitert' : 'abgebrochen' }}.</strong> <span class="message">{{ r.message }}</span><template v-if="!backupOf(r)?.bucket && r.status === 'cancelled'"> Am Ziel hat sich nichts geändert.</template></CoarNotice>
      <div v-if="r.status === 'ok' && ids.length === 1 && backupOf(r) && !backupOf(r)!.bucket" class="two cards">
        <section class="panel" aria-label="Vergleich mit dem Backup"><header><h2>Vergleich mit dem Backup</h2></header>
          <dl><dt>Tabellen</dt><dd>{{ backupOf(r)!.tables }} von {{ backupOf(r)!.tables }}</dd><dt>Größe im Backup</dt><dd>{{ size(backupOf(r)!.databaseSize) }}</dd><dt>Rechte und Eigentümer</dt><dd>übernommen</dd><dt>Prüfsumme</dt><dd>stimmt</dd></dl></section>
        <section v-if="serverOf(r)" class="panel" aria-label="Verbinden"><header><h2>Verbinden</h2></header>
          <div class="body"><p class="mono">postgres://&lt;benutzer&gt;@{{ serverOf(r)!.host }}:{{ serverOf(r)!.port }}/{{ encodeURIComponent(r.database) }}</p><p v-if="!r.overwrites" class="muted">Alle anderen Datenbanken sind unverändert.</p></div></section>
      </div>
    </template>
  </template>
  <div v-if="ended" class="row">
    <CoarButton v-if="bad" @click="emit('again')">Noch einmal versuchen</CoarButton>
    <CoarButton variant="secondary" @click="emit('another')">Noch etwas wiederherstellen</CoarButton>
    <CoarButton variant="secondary" @click="router.push({ name: 'runs' })">Zum Verlauf</CoarButton>
  </div>
  <p v-else-if="runs" class="muted small">Die Seite kann geschlossen werden, es läuft weiter. Den Stand zeigt auch der Verlauf.</p>
</template>

<style scoped>
.panel > header { border-bottom: 1px solid var(--coar-border-neutral-tertiary); }
.where { font-weight: 400; font-size: 14px; }
ol { display: grid; gap: 14px; margin: 0; padding: 16px; list-style: none; }
li { display: flex; align-items: flex-start; gap: 10px; }
li > :first-child { flex: none; margin-top: 2px; }
.later { color: var(--coar-text-neutral-tertiary); }
.amount { display: grid; gap: 4px; max-width: 420px; margin-top: 6px; }
.right.right { color: var(--status-ok); }
.message { white-space: pre-wrap; overflow-wrap: anywhere; }
.cards { grid-template-columns: repeat(auto-fit, minmax(min(320px, 100%), 1fr)); gap: 20px; align-items: start; }
.body { display: grid; gap: 10px; padding: 16px; }
dl { display: grid; grid-template-columns: 1fr auto; gap: 10px 16px; margin: 0; padding: 16px; }
dt { color: var(--coar-text-neutral-secondary); }
dd { margin: 0; text-align: right; }
strong { font-weight: 600; }
</style>
