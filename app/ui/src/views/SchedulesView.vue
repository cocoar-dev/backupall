<script setup lang="ts">
import { CoarButton, CoarSwitch, useDialog } from '@cocoar/vue-ui';
import { computed } from 'vue';
import { call, overview, type Schedule, useAction } from '../api';
import ScheduleDialog from '../components/ScheduleDialog.vue';
import { describeRetention, describeTimes, when } from '../format';

const act = useAction();
const dialog = useDialog();
const schedules = computed(() => overview.value!.schedules);
const used = (s: Schedule) => overview.value!.servers.flatMap((server) => server.databases).filter((d) => !d.goneAt && d.scheduleId === s.id).length;
const edit = (schedule?: Schedule) => dialog.open(ScheduleDialog, { title: schedule ? schedule.name : 'Neuer Zeitplan', size: 'l', closeOnBackdropClick: false }, { schedule });
const toggle = (s: Schedule, on: boolean) => act(() => call('PUT', `/schedules/${s.id}`, { name: s.name, times: s.times, retention: s.retention, paused: !on }), on ? 'Läuft wieder.' : 'Pausiert.');
async function remove(s: Schedule) {
  if (await dialog.confirm({ title: 'Zeitplan löschen?', message: `„${s.name}“ wird gelöscht. Backups bleiben erhalten.`, confirmText: 'Löschen', cancelText: 'Abbrechen', confirmVariant: 'danger' }).result.catch(() => false)) await act(() => call('DELETE', `/schedules/${s.id}`), 'Zeitplan gelöscht.');
}
</script>

<template>
  <div class="page">
    <div class="row"><h1 class="grow">Zeitpläne</h1><CoarButton icon-start="plus" @click="edit()">Zeitplan</CoarButton></div>
    <p v-if="!schedules.length" class="muted">Noch kein Zeitplan.</p>
    <article v-for="s in schedules" :key="s.id" class="panel card stack" :aria-label="s.name">
      <div class="row">
        <h2 class="grow">{{ s.name }}</h2>
        <CoarSwitch :model-value="!s.paused" label="Aktiv" size="s" @update:model-value="(on: boolean) => toggle(s, on)" />
      </div>
      <dl>
        <dt>Läuft</dt><dd>{{ describeTimes(s.times) }}</dd>
        <dt>Nächster Lauf</dt><dd>{{ s.nextRun ? when(s.nextRun) : 'pausiert' }}</dd>
        <dt>Behält</dt><dd>{{ describeRetention(s.retention) }}</dd>
        <dt>Datenbanken</dt><dd>{{ used(s) }}</dd>
      </dl>
      <div class="row">
        <CoarButton variant="secondary" size="s" icon-start="pencil" @click="edit(s)">Bearbeiten</CoarButton>
        <CoarButton variant="secondary" size="s" icon-start="play" :disabled="!used(s)" @click="act(() => call('POST', `/schedules/${s.id}/run`), 'Backups eingereiht.')">Jetzt sichern</CoarButton>
        <span class="grow" />
        <CoarButton variant="ghost" size="s" icon-start="trash-2" :aria-label="`${s.name} löschen`" @click="remove(s)" />
      </div>
    </article>
  </div>
</template>

<style scoped>
.card { padding: 16px; gap: 12px; }
dl { display: grid; grid-template-columns: max-content 1fr; gap: 4px 20px; margin: 0; }
dt { color: var(--coar-text-neutral-secondary); }
dd { margin: 0; }
</style>
