<script setup lang="ts">
import { CoarButton, CoarFormField, CoarPasswordInput, CoarSelect, CoarSwitch } from '@cocoar/vue-ui';
import { ref } from 'vue';
import { call, overview, type Times, useAction } from '../api';
import BackupKey from '../components/BackupKey.vue';
import TimesEditor from '../components/TimesEditor.vue';
import { size } from '../format';

const act = useAction();
const settings = overview.value!.settings;
const zones = Intl.supportedValuesOf('timeZone').map((z) => ({ value: z, label: z }));
const timeZone = ref<string | null>(settings.timeZone);
const probing = ref(settings.probes !== null);
const probes = ref<Times>(settings.probes ?? { kind: 'weekly', everyHours: 6, at: ['10:00'], weekdays: [0], monthDays: [1], cron: null });
const valid = ref(true);
const save = () => act(() => call('PUT', '/settings', { timeZone: timeZone.value, probes: probing.value ? probes.value : null }), 'Einstellungen gespeichert.');

const password = ref('');
const key = ref('');
const showKey = () => act(async () => { key.value = (await call<{ key: string }>('POST', '/key', { password: password.value })).key; password.value = ''; });
</script>

<template>
  <div class="page">
    <h1>Einstellungen</h1>
    <section class="panel box stack">
      <h2>Zeiten</h2>
      <CoarFormField label="Zeitzone" hint="Gilt für alle Zeitpläne."><CoarSelect v-model="timeZone" :options="zones" searchable /></CoarFormField>
      <div class="tight">
        <CoarSwitch v-model="probing" label="Regelmäßiger Probe-Restore" />
        <p class="muted small">Spielt das neueste Backup jeder Datenbank in einen Wegwerf-Server ein. Erst das zeigt, dass es sich wirklich wiederherstellen lässt. Große Datenbanken brauchen dafür Zeit und Platz.</p>
      </div>
      <TimesEditor v-if="probing" v-model="probes" @valid="valid = $event" />
      <div><CoarButton :disabled="!timeZone || (probing && !valid)" @click="save">Speichern</CoarButton></div>
    </section>
    <section class="panel box stack">
      <h2>Schlüssel der Backups</h2>
      <p class="muted">Ohne ihn lassen sich die Backups nicht lesen. Er gehört an einen Ort außerhalb des NAS.</p>
      <BackupKey v-if="key" :value="key" />
      <form v-else class="row end" @submit.prevent="showKey">
        <CoarFormField label="Passwort der App" class="grow"><CoarPasswordInput v-model="password" /></CoarFormField>
        <CoarButton type="submit" variant="secondary" icon-start="key-round" :disabled="!password">Anzeigen</CoarButton>
      </form>
    </section>
    <section class="panel box stack">
      <h2>Speicher</h2>
      <p v-if="overview!.store.free !== null">{{ size(overview!.store.free) }} von {{ size(overview!.store.total!) }} frei.</p>
      <div><CoarButton variant="secondary" size="s" icon-start="refresh-cw" @click="act(() => call('POST', '/backups/reload'), 'Backup-Ordner neu eingelesen.')">Backup-Ordner neu einlesen</CoarButton></div>
    </section>
  </div>
</template>

<style scoped>
.page { max-width: 760px; }
.box { padding: 20px; }
.end { align-items: flex-end; }
</style>
