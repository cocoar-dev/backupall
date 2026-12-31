<script setup lang="ts">
import { CoarButton, CoarDialogFooter, CoarFormField, CoarNotice, CoarNumberInput, CoarPasswordInput, CoarSegmentedControl, CoarTextInput, useDialog } from '@cocoar/vue-ui';
import { computed, reactive, ref } from 'vue';
import { call, type Server, useAction } from '../api';
import { count } from '../format';

const props = defineProps<{ server?: Server; close: (saved?: boolean) => void }>();
const act = useAction();
const dialog = useDialog();
const form = reactive({ kind: props.server?.kind ?? ('postgres' as Server['kind']), region: props.server?.region ?? '', name: props.server?.name ?? '', host: props.server?.host ?? '', port: props.server?.port ?? 5432, username: props.server?.username ?? '', password: '', parallel: props.server?.parallel ?? 1 });
const s3 = computed(() => form.kind === 's3');
const body = () => ({ ...form, username: form.username || (s3.value ? '' : 'postgres'), region: s3.value ? form.region.trim() || null : null });
const busy = ref('');
const result = ref<{ ok: boolean; text: string } | null>(null);

async function test() {
  busy.value = 'test';
  try {
    const found = await call<{ version: string; superuser: boolean; databases: number; denied: string[] }>('POST', `/servers/test${props.server ? `?id=${props.server.id}` : ''}`, body());
    if (s3.value) result.value = { ok: !found.denied.length, text: `${count(found.databases, 'Bucket', 'Buckets')} gefunden.${found.denied.length ? ` Der Schlüssel darf nicht hineinsehen: ${found.denied.join(', ')}` : ''}` };
    else result.value = { ok: found.superuser, text: `PostgreSQL ${found.version}, ${count(found.databases, 'Datenbank', 'Datenbanken')}.${found.superuser ? '' : ' Der Benutzer ist kein Superuser: Passwörter der Rollen fehlen dann im Backup, und Datenbanken ohne Leserecht scheitern.'}` };
  } catch (e) { result.value = { ok: false, text: (e as Error).message }; }
  busy.value = '';
}
async function save() {
  busy.value = 'save';
  if (await act(() => (props.server ? call('PUT', `/servers/${props.server.id}`, body()) : call('POST', '/servers', body())), 'Server gespeichert.')) props.close(true);
  busy.value = '';
}
async function remove() {
  const sure = await dialog.confirm({ title: 'Server entfernen?', message: 'Regeln und Auswahl gehen verloren. Die Backups bleiben erhalten und wiederherstellbar.', confirmText: 'Entfernen', cancelText: 'Abbrechen', confirmVariant: 'danger' }).result.catch(() => false);
  if (sure && (await act(() => call('DELETE', `/servers/${props.server!.id}`), 'Server entfernt.'))) props.close(true);
}
</script>

<template>
  <div class="stack">
    <CoarSegmentedControl v-if="!server" v-model="form.kind" :options="[{ value: 'postgres', label: 'PostgreSQL' }, { value: 's3', label: 'S3-Speicher' }]" aria-label="Art" @update:model-value="result = null" />
    <CoarFormField label="Name" :hint="server ? '' : 'Danach heißt auch der Ordner der Backups. Er ändert sich später nicht mehr.'"><CoarTextInput v-model="form.name" :placeholder="s3 ? 'Ablage' : 'Prod'" /></CoarFormField>
    <template v-if="s3">
      <div class="address wide">
        <CoarFormField label="Adresse"><CoarTextInput v-model="form.host" placeholder="http://192.0.2.10:8333" /></CoarFormField>
        <CoarFormField label="Region"><CoarTextInput v-model="form.region" placeholder="us-east-1" /></CoarFormField>
      </div>
      <div class="two">
        <CoarFormField label="Zugangsschlüssel" hint="Lesen und Auflisten genügen zum Sichern. Schreiben braucht er nur, um Dateien zurückzulegen."><CoarTextInput v-model="form.username" /></CoarFormField>
        <CoarFormField label="Geheimer Schlüssel"><CoarPasswordInput v-model="form.password" :placeholder="server ? 'unverändert' : ''" /></CoarFormField>
      </div>
    </template>
    <template v-else>
    <div class="address">
      <CoarFormField label="Adresse"><CoarTextInput v-model="form.host" placeholder="192.0.2.10" /></CoarFormField>
      <CoarFormField label="Port"><CoarTextInput :model-value="String(form.port)" @update:model-value="(p) => (form.port = Number(p) || 0)" /></CoarFormField>
    </div>
    <div class="two">
      <CoarFormField label="Benutzer" hint="Am besten ein Superuser, damit Rollen samt Passwörtern gesichert werden."><CoarTextInput v-model="form.username" placeholder="postgres" /></CoarFormField>
      <CoarFormField label="Passwort"><CoarPasswordInput v-model="form.password" :placeholder="server ? 'unverändert' : ''" /></CoarFormField>
    </div>
    </template>
    <CoarFormField :label="s3 ? 'Buckets gleichzeitig sichern' : 'Datenbanken gleichzeitig sichern'"><CoarNumberInput v-model="form.parallel" :min="1" :max="8" stepper-buttons="both" /></CoarFormField>
    <CoarNotice v-if="result" :variant="result.ok ? 'success' : 'warning'">{{ result.text }}</CoarNotice>
    <CoarDialogFooter>
      <CoarButton v-if="server" variant="danger" @click="remove">Entfernen</CoarButton>
      <CoarButton variant="secondary" :loading="busy === 'test'" @click="test">Verbindung testen</CoarButton>
      <CoarButton :disabled="!form.name.trim() || !form.host.trim() || (s3 && !form.username.trim())" :loading="busy === 'save'" @click="save">Speichern</CoarButton>
    </CoarDialogFooter>
  </div>
</template>

<style scoped>
.address { display: grid; grid-template-columns: minmax(0, 1fr) 110px; gap: 12px; }
.wide { grid-template-columns: minmax(0, 1fr) 140px; }
</style>
