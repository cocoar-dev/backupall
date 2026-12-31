<script setup lang="ts">
import { CoarButton, CoarDialogFooter, CoarFormField, CoarNotice, CoarNumberInput, CoarPasswordInput, CoarTextInput, useDialog } from '@cocoar/vue-ui';
import { reactive, ref } from 'vue';
import { call, type Server, useAction } from '../api';
import { count } from '../format';

const props = defineProps<{ server?: Server; close: (saved?: boolean) => void }>();
const act = useAction();
const dialog = useDialog();
const form = reactive({ name: props.server?.name ?? '', host: props.server?.host ?? '', port: props.server?.port ?? 5432, username: props.server?.username ?? 'postgres', password: '', parallel: props.server?.parallel ?? 1 });
const busy = ref('');
const result = ref<{ ok: boolean; text: string } | null>(null);

async function test() {
  busy.value = 'test';
  try {
    const found = await call<{ version: string; superuser: boolean; databases: number }>('POST', `/servers/test${props.server ? `?id=${props.server.id}` : ''}`, form);
    result.value = { ok: found.superuser, text: `PostgreSQL ${found.version}, ${count(found.databases, 'Datenbank', 'Datenbanken')}.${found.superuser ? '' : ' Der Benutzer ist kein Superuser: Passwörter der Rollen fehlen dann im Backup, und Datenbanken ohne Leserecht scheitern.'}` };
  } catch (e) { result.value = { ok: false, text: (e as Error).message }; }
  busy.value = '';
}
async function save() {
  busy.value = 'save';
  if (await act(() => (props.server ? call('PUT', `/servers/${props.server.id}`, form) : call('POST', '/servers', form)), 'Server gespeichert.')) props.close(true);
  busy.value = '';
}
async function remove() {
  const sure = await dialog.confirm({ title: 'Server entfernen?', message: 'Regeln und Auswahl gehen verloren. Die Backups bleiben erhalten und wiederherstellbar.', confirmText: 'Entfernen', cancelText: 'Abbrechen', confirmVariant: 'danger' }).result.catch(() => false);
  if (sure && (await act(() => call('DELETE', `/servers/${props.server!.id}`), 'Server entfernt.'))) props.close(true);
}
</script>

<template>
  <div class="stack">
    <CoarFormField label="Name" :hint="server ? '' : 'Danach heißt auch der Ordner der Backups. Er ändert sich später nicht mehr.'"><CoarTextInput v-model="form.name" placeholder="Prod" /></CoarFormField>
    <div class="address">
      <CoarFormField label="Adresse"><CoarTextInput v-model="form.host" placeholder="192.0.2.10" /></CoarFormField>
      <CoarFormField label="Port"><CoarTextInput :model-value="String(form.port)" @update:model-value="(p) => (form.port = Number(p) || 0)" /></CoarFormField>
    </div>
    <div class="two">
      <CoarFormField label="Benutzer" hint="Am besten ein Superuser, damit Rollen samt Passwörtern gesichert werden."><CoarTextInput v-model="form.username" /></CoarFormField>
      <CoarFormField label="Passwort"><CoarPasswordInput v-model="form.password" :placeholder="server ? 'unverändert' : ''" /></CoarFormField>
    </div>
    <CoarFormField label="Datenbanken gleichzeitig sichern"><CoarNumberInput v-model="form.parallel" :min="1" :max="8" stepper-buttons="both" /></CoarFormField>
    <CoarNotice v-if="result" :variant="result.ok ? 'success' : 'warning'">{{ result.text }}</CoarNotice>
    <CoarDialogFooter>
      <CoarButton v-if="server" variant="danger" @click="remove">Entfernen</CoarButton>
      <CoarButton variant="secondary" :loading="busy === 'test'" @click="test">Verbindung testen</CoarButton>
      <CoarButton :disabled="!form.name.trim() || !form.host.trim() || !form.username.trim()" :loading="busy === 'save'" @click="save">Speichern</CoarButton>
    </CoarDialogFooter>
  </div>
</template>

<style scoped>
.address { display: grid; grid-template-columns: minmax(0, 1fr) 110px; gap: 12px; }
</style>
