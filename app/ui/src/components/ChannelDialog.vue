<script setup lang="ts">
import { CoarButton, CoarDialogFooter, CoarFormField, CoarNotice, CoarPasswordInput, CoarSegmentedControl, CoarSelect, CoarSwitch, CoarTextInput, useDialog } from '@cocoar/vue-ui';
import { computed, reactive, ref } from 'vue';
import { call, type Times, useAction } from '../api';
import { weekdays } from '../format';
import { type Channel, type ChannelKind, events, inputOf, kinds } from '../notifications';

const props = defineProps<{ channel?: Channel; close: (saved?: boolean) => void }>();
const act = useAction();
const dialog = useDialog();
const form = reactive(props.channel ? { ...inputOf(props.channel), settings: { ...props.channel.settings }, secret: '' } : {
  kind: 'homeassistant' as ChannelKind, name: kinds.homeassistant.label, secret: '', events: events.map((e) => e.value), summary: null as Times | null, paused: false,
  settings: { url: '', service: '', host: '', port: 587, tls: 'starttls' as 'starttls' | 'tls' | 'none', user: '', from: '', to: '' },
});
const s = form.settings;
const kindOptions = Object.entries(kinds).map(([value, k]) => ({ value: value as ChannelKind, label: k.label }));
function choose(kind: ChannelKind) {
  if (form.name === kinds[form.kind].label) form.name = kinds[kind].label;
  form.kind = kind;
  form.secret = '';
  result.value = null;
}
const unchanged = props.channel?.hasSecret ? 'unverändert' : '';

const tlsOptions = [{ value: 'starttls', label: 'STARTTLS (Port 587)' }, { value: 'tls', label: 'TLS (Port 465)' }, { value: 'none', label: 'Keine' }];
function chooseTls(tls: 'starttls' | 'tls' | 'none' | null) {
  if ([587, 465].includes(s.port)) s.port = tls === 'tls' ? 465 : 587;
  s.tls = tls ?? 'starttls';
}

const summary = computed({
  get: () => form.summary?.kind ?? 'none',
  set: (kind: string) => (form.summary = kind === 'none' ? null : { kind: kind as 'daily' | 'weekly', everyHours: 1, at: form.summary?.at ?? ['08:00'], weekdays: form.summary?.weekdays ?? [1], monthDays: null, cron: null }),
});
const dayOptions = weekdays.map(([value, label]) => ({ value, label }));

const found = ref(s.service ? [s.service] : []);
const services = computed(() => found.value.map((name) => ({ value: name, label: name === 'persistent_notification' ? 'persistent_notification (nur in Home Assistant)' : name })));
const query = props.channel ? `?id=${props.channel.id}` : '';
const busy = ref('');
const result = ref<{ ok: boolean; text: string } | null>(null);
async function ask(what: string, work: () => Promise<string>) {
  busy.value = what;
  try { result.value = { ok: true, text: await work() }; } catch (e) { result.value = { ok: false, text: (e as Error).message }; }
  busy.value = '';
}
const loadServices = () => ask('services', async () => {
  found.value = await call<string[]>('POST', `/notifications/services${query}`, form);
  if (!found.value.includes(s.service ?? '')) s.service = found.value.find((n) => n.startsWith('mobile_app_')) ?? found.value[0] ?? '';
  return `Verbunden. Dienste für Meldungen: ${found.value.length}.`;
});
const test = () => ask('test', async () => { await call('POST', `/notifications/test${query}`, form); return 'Die Testmeldung ist verschickt.'; });

const secretMissing = computed(() => !form.secret && !props.channel?.hasSecret);
const complete = computed(() => form.name.trim() && (form.kind === 'webhook' ? !secretMissing.value
  : form.kind === 'mail' ? s.host?.trim() && s.from?.trim() && s.to?.trim() && (!s.user?.trim() || !secretMissing.value) : s.url?.trim() && s.service && !secretMissing.value));
async function save() {
  busy.value = 'save';
  if (await act(() => (props.channel ? call('PUT', `/notifications/channels/${props.channel.id}`, form) : call('POST', '/notifications/channels', form)), 'Kanal gespeichert.')) props.close(true);
  busy.value = '';
}
async function remove() {
  const sure = await dialog.confirm({ title: 'Kanal entfernen?', message: `Über „${props.channel!.name}“ kommt dann keine Meldung mehr.`, confirmText: 'Entfernen', cancelText: 'Abbrechen', confirmVariant: 'danger' }).result.catch(() => false);
  if (sure && (await act(() => call('DELETE', `/notifications/channels/${props.channel!.id}`), 'Kanal entfernt.'))) props.close(true);
}
</script>

<template>
  <div class="stack">
    <CoarSegmentedControl v-if="!channel" :model-value="form.kind" :options="kindOptions" aria-label="Art" @update:model-value="choose" />
    <CoarFormField label="Name"><CoarTextInput v-model="form.name" /></CoarFormField>

    <template v-if="form.kind === 'homeassistant'">
      <CoarFormField label="Adresse"><CoarTextInput :model-value="s.url ?? ''" placeholder="http://192.0.2.20:8123" @update:model-value="(v) => (s.url = v)" /></CoarFormField>
      <CoarFormField label="Token" hint="In Home Assistant im eigenen Profil unter Sicherheit: Langlebige Zugriffstoken."><CoarPasswordInput v-model="form.secret" :placeholder="unchanged" /></CoarFormField>
      <div class="row end">
        <CoarFormField label="Dienst" class="grow"><CoarSelect v-model="s.service" :options="services" :placeholder="services.length ? '' : 'Zuerst laden'" searchable /></CoarFormField>
        <CoarButton variant="secondary" icon-start="refresh-cw" :disabled="!s.url?.trim() || secretMissing" :loading="busy === 'services'" @click="loadServices">Dienste laden</CoarButton>
      </div>
    </template>

    <template v-else-if="form.kind === 'mail'">
      <div class="server">
        <CoarFormField label="Mailserver"><CoarTextInput :model-value="s.host ?? ''" placeholder="smtp.example.org" @update:model-value="(v) => (s.host = v)" /></CoarFormField>
        <CoarFormField label="Port"><CoarTextInput :model-value="String(s.port)" @update:model-value="(p) => (s.port = Number(p) || 0)" /></CoarFormField>
      </div>
      <CoarFormField label="Verschlüsselung"><CoarSelect :model-value="s.tls" :options="tlsOptions" @update:model-value="(t) => chooseTls(t as typeof s.tls)" /></CoarFormField>
      <CoarNotice v-if="s.tls === 'none' && s.user?.trim()" variant="warning">Ohne Verschlüsselung geht das Passwort lesbar durchs Netz.</CoarNotice>
      <div class="two">
        <CoarFormField label="Benutzer" hint="Leer lassen, wenn der Server keine Anmeldung braucht."><CoarTextInput :model-value="s.user ?? ''" @update:model-value="(v) => (s.user = v)" /></CoarFormField>
        <CoarFormField label="Passwort"><CoarPasswordInput v-model="form.secret" :placeholder="unchanged" /></CoarFormField>
      </div>
      <div class="two">
        <CoarFormField label="Absender"><CoarTextInput :model-value="s.from ?? ''" placeholder="backupall@example.org" @update:model-value="(v) => (s.from = v)" /></CoarFormField>
        <CoarFormField label="Empfänger" hint="Mehrere mit Komma trennen."><CoarTextInput :model-value="s.to ?? ''" placeholder="admin@example.org" @update:model-value="(v) => (s.to = v)" /></CoarFormField>
      </div>
    </template>

    <CoarFormField v-else label="Adresse" hint="Bekommt ein POST mit JSON: kind, title, text und at. Die Adresse wird verschlüsselt gespeichert und nicht mehr angezeigt.">
      <CoarPasswordInput v-model="form.secret" :placeholder="unchanged || 'https://example.org/hook'" />
    </CoarFormField>

    <div class="summary">
      <CoarFormField label="Zusammenfassung"><CoarSelect v-model="summary" :options="[{ value: 'none', label: 'Keine' }, { value: 'daily', label: 'Täglich' }, { value: 'weekly', label: 'Wöchentlich' }]" /></CoarFormField>
      <CoarFormField v-if="form.summary?.kind === 'weekly'" label="Tag"><CoarSelect :model-value="form.summary.weekdays![0]" :options="dayOptions" @update:model-value="(d) => (form.summary!.weekdays = [Number(d ?? 1)])" /></CoarFormField>
      <label v-if="form.summary" class="time"><span>Uhrzeit</span><input v-model="form.summary.at![0]" type="time" /></label>
    </div>
    <CoarSwitch v-if="channel" :model-value="!form.paused" label="Aktiv" @update:model-value="(on: boolean) => (form.paused = !on)" />
    <CoarNotice v-if="result" :variant="result.ok ? 'success' : 'warning'">{{ result.text }}</CoarNotice>
    <CoarDialogFooter>
      <CoarButton v-if="channel" variant="danger" @click="remove">Entfernen</CoarButton>
      <CoarButton variant="secondary" :disabled="!complete" :loading="busy === 'test'" @click="test">Testen</CoarButton>
      <CoarButton :disabled="!complete" :loading="busy === 'save'" @click="save">Speichern</CoarButton>
    </CoarDialogFooter>
  </div>
</template>

<style scoped>
.server { display: grid; grid-template-columns: minmax(0, 1fr) 110px; gap: 12px; }
.summary { display: grid; grid-template-columns: repeat(auto-fit, minmax(130px, 1fr)); gap: 12px; }
.end { align-items: flex-end; }
.time { display: grid; gap: 2px; align-content: start; font-size: 13px; font-weight: 500; line-height: 1.4; }
.time input { height: 34px; padding: 0 8px; border: 1px solid var(--coar-border-input); border-radius: 6px; background: var(--coar-background-neutral-primary); color: inherit; font: inherit; }
.time input:focus-visible { outline: 2px solid var(--coar-border-accent-primary); outline-offset: 2px; }
</style>
