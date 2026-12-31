<script setup lang="ts">
import { CoarButton, CoarCheckbox, CoarFormField, CoarNotice, CoarPasswordInput } from '@cocoar/vue-ui';
import { computed, ref } from 'vue';
import { call, loadSession, session } from '../api';
import BackupKey from '../components/BackupKey.vue';

const password = ref('');
const again = ref('');
const key = ref('');
const kept = ref(false);
const busy = ref(false);
const error = ref('');
const setup = computed(() => session.state === 'setup');
const valid = computed(() => (setup.value ? password.value.length >= 10 && password.value === again.value : password.value.length > 0));

async function submit() {
  if (!valid.value || busy.value) return;
  busy.value = true;
  error.value = '';
  try {
    if (setup.value) key.value = (await call<{ key: string }>('POST', '/setup', { password: password.value })).key;
    else { await call('POST', '/login', { password: password.value }); await loadSession(); }
  } catch (e) { error.value = (e as Error).message; }
  busy.value = false;
}
</script>

<template>
  <main class="center">
    <div v-if="key" class="panel gate stack">
      <h1>Schlüssel aufheben</h1>
      <p>Mit diesem Schlüssel sind alle Backups verschlüsselt. Lege ihn in deinen Passwortmanager. Fällt das NAS aus und der Schlüssel fehlt, sind die Backups wertlos.</p>
      <BackupKey :value="key" />
      <CoarCheckbox v-model="kept" label="Ich habe den Schlüssel außerhalb des NAS gespeichert" />
      <CoarButton :disabled="!kept" @click="loadSession">Weiter</CoarButton>
    </div>
    <form v-else class="panel gate stack" @submit.prevent="submit">
      <h1>backupall</h1>
      <p v-if="setup">Willkommen. Lege zuerst ein Passwort für die App fest, mit mindestens 10 Zeichen.</p>
      <CoarFormField label="Passwort"><CoarPasswordInput v-model="password" /></CoarFormField>
      <CoarFormField v-if="setup" label="Passwort wiederholen" :error="again && again !== password ? 'Die Passwörter sind verschieden.' : []"><CoarPasswordInput v-model="again" /></CoarFormField>
      <CoarNotice v-if="error" variant="error">{{ error }}</CoarNotice>
      <CoarButton type="submit" :disabled="!valid" :loading="busy">{{ setup ? 'Einrichten' : 'Anmelden' }}</CoarButton>
    </form>
  </main>
</template>
