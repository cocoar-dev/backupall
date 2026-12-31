<script setup lang="ts">
import { CoarButton, CoarSegmentedControl, CoarTable, CoarTag } from '@cocoar/vue-ui';
import { computed, ref, watch } from 'vue';
import { call, overview, type Run, useAction } from '../api';
import { duration, size, triggers, when } from '../format';

const act = useAction();
const runs = ref<Run[]>([]);
const filter = ref<'all' | 'failed'>('all');
watch(overview, async () => { try { runs.value = await call<Run[]>('GET', '/runs'); } catch { /* The next look tries again. */ } }, { immediate: true });
const shown = computed(() => runs.value.filter((r) => filter.value === 'all' || r.status === 'failed'));
const kinds = { backup: 'Backup', restore: 'Restore', probe: 'Probe' };
const states = { queued: ['wartet', 'neutral'], running: ['läuft', 'info'], ok: ['fertig', 'success'], failed: ['gescheitert', 'error'], cancelled: ['abgebrochen', 'neutral'] } as const;
const took = (r: Run) => (r.startedAt ? duration((new Date(r.finishedAt ?? Date.now()).getTime() - new Date(r.startedAt).getTime()) / 1000) : '–');
</script>

<template>
  <div class="page">
    <div class="row"><h1 class="grow">Verlauf</h1><CoarSegmentedControl v-model="filter" :options="[{ value: 'all', label: 'Alles' }, { value: 'failed', label: 'Fehler' }]" aria-label="Anzeige" /></div>
    <div class="panel scroll">
      <CoarTable compact variant="plain">
        <thead><tr><th>Beginn</th><th>Was</th><th>Quelle</th><th>Status</th><th>Dauer</th><th>Größe</th><th><span class="visually-hidden">Aktionen</span></th></tr></thead>
        <tbody>
          <tr v-for="r in shown" :key="r.id" :data-testid="`run-${r.kind}-${r.database}`">
            <td class="nowrap">{{ when(r.startedAt ?? r.createdAt) }}</td>
            <td>{{ kinds[r.kind] }}<div class="muted small">{{ triggers[r.trigger] ?? r.trigger }}</div></td>
            <td class="name">{{ r.database }}<div class="muted small">{{ r.serverName }}</div></td>
            <td class="state"><CoarTag size="s" :variant="states[r.status][1]">{{ states[r.status][0] }}</CoarTag> <span v-if="r.status === 'running'" class="small">{{ r.step }}{{ r.total ? `, ${r.done} von ${r.total} Dateien` : '' }}</span><div v-if="r.message" class="small message" :class="r.status === 'failed' ? 'bad' : 'muted'">{{ r.message }}</div></td>
            <td class="nowrap">{{ took(r) }}</td>
            <td class="nowrap">{{ r.bytes ? size(r.bytes) : '–' }}</td>
            <td><div class="actions"><CoarButton v-if="r.status === 'queued' || r.status === 'running'" variant="secondary" size="xs" @click="act(() => call('POST', `/runs/${r.id}/cancel`))">Abbrechen</CoarButton></div></td>
          </tr>
        </tbody>
      </CoarTable>
      <p v-if="!shown.length" class="muted none">{{ filter === 'failed' ? 'Kein Fehler.' : 'Noch nichts gelaufen.' }}</p>
    </div>
  </div>
</template>

<style scoped>
.name { overflow-wrap: anywhere; min-width: 140px; }
.state { max-width: 460px; }
.message { white-space: pre-wrap; overflow-wrap: anywhere; }
.none { padding: 16px; }
</style>
