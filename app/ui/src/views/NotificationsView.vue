<script setup lang="ts">
import { CoarButton, CoarCheckbox, CoarIcon, CoarSwitch, CoarTable, CoarTag, useDialog } from '@cocoar/vue-ui';
import { ref, watch } from 'vue';
import { call, overview, useAction } from '../api';
import ChannelDialog from '../components/ChannelDialog.vue';
import { describeTimes, when } from '../format';
import { type Channel, events, inputOf, kinds, type Notifications, type NotifyEvent } from '../notifications';

const act = useAction();
const dialog = useDialog();
const data = ref<Notifications | null>(null);
// Comes with every look at the overview, also after an action.
watch(overview, async () => { try { data.value = await call<Notifications>('GET', '/notifications'); } catch { /* The next look tries again. */ } }, { immediate: true });

const target = (c: Channel) => ({ homeassistant: `notify.${c.settings.service} über ${c.settings.url}`, mail: `an ${c.settings.to} über ${c.settings.host}`, webhook: `an ${c.settings.host}` })[c.kind];
const edit = (channel?: Channel) => dialog.open(ChannelDialog, { title: channel ? channel.name : 'Neuer Kanal', size: 'm', closeOnBackdropClick: false }, { channel });
const change = (c: Channel, part: Partial<Channel>, done?: string) => act(() => call('PUT', `/notifications/channels/${c.id}`, { ...inputOf(c), ...part }), done);
const toggle = (c: Channel, event: NotifyEvent, on: boolean) => change(c, { events: on ? [...c.events, event] : c.events.filter((e) => e !== event) });
const testing = ref(0);
async function test(c: Channel) {
  testing.value = c.id;
  await act(async () => {
    try { await call('POST', `/notifications/channels/${c.id}/test`); } finally { data.value = await call<Notifications>('GET', '/notifications'); }
  }, 'Die Testmeldung ist verschickt.');
  testing.value = 0;
}
const icons = { problem: 'triangle-alert', recovered: 'check', restored: 'archive-restore', summary: 'mail' };
</script>

<template>
  <div class="page">
    <div class="row"><h1 class="grow">Meldungen</h1><CoarButton icon-start="plus" @click="edit()">Kanal</CoarButton></div>
    <template v-if="data">
      <section v-if="!data.channels.length" class="panel empty stack">
        <h2>Noch kein Kanal</h2>
        <p class="muted">Ein Kanal meldet dir, wenn ein Backup scheitert oder ausbleibt: über Home Assistant aufs Handy, per E-Mail oder an einen Webhook.</p>
        <div><CoarButton variant="secondary" icon-start="plus" @click="edit()">Kanal hinzufügen</CoarButton></div>
      </section>
      <template v-else>
        <section class="panel">
          <header><h2>Kanäle</h2></header>
          <ul>
            <li v-for="c in data.channels" :key="c.id" :data-testid="`channel-${c.name}`">
              <CoarIcon :name="kinds[c.kind].icon" size="m" />
              <div class="text">
                <strong>{{ c.name }}</strong>
                <div class="muted small">{{ target(c) }}</div>
                <div v-if="c.lastError" class="bad small">{{ when(c.lastErrorAt!) }}: {{ c.lastError }}{{ c.waiting ? ' Ein neuer Versuch folgt.' : '' }}</div>
                <div v-if="c.lastOkAt" class="muted small">Zuletzt angekommen: {{ when(c.lastOkAt) }}</div>
              </div>
              <div class="row">
                <CoarButton variant="secondary" size="s" icon-start="send" :loading="testing === c.id" @click="test(c)">Testen</CoarButton>
                <CoarButton variant="secondary" size="s" icon-start="pencil" :aria-label="`${c.name} bearbeiten`" @click="edit(c)" />
                <CoarSwitch :model-value="!c.paused" label="Aktiv" size="s" @update:model-value="(on: boolean) => change(c, { paused: !on }, on ? 'Kanal eingeschaltet.' : 'Kanal ausgeschaltet.')" />
              </div>
            </li>
          </ul>
        </section>
        <section class="panel">
          <header><h2>Was wird gemeldet</h2></header>
          <div class="scroll">
            <CoarTable compact variant="plain">
              <thead><tr><th>Ereignis</th><th v-for="c in data.channels" :key="c.id">{{ c.name }}</th></tr></thead>
              <tbody>
                <tr v-for="e in events" :key="e.value">
                  <td class="event">{{ e.label }}<div class="muted small">{{ e.hint }}</div></td>
                  <td v-for="c in data.channels" :key="c.id"><CoarCheckbox class="check" :model-value="c.events.includes(e.value)" :label="`${e.label} an ${c.name}`" :disabled="c.paused" @update:model-value="(on) => toggle(c, e.value, !!on)" /></td>
                </tr>
                <tr>
                  <td class="event">Zusammenfassung<div class="muted small">Zahlen und offene Probleme, auch wenn alles läuft.</div></td>
                  <td v-for="c in data.channels" :key="c.id" class="small"><CoarButton variant="tertiary" size="xs" :aria-label="`Zusammenfassung an ${c.name}`" @click="edit(c)">{{ c.summary ? describeTimes(c.summary) : 'keine' }}</CoarButton></td>
                </tr>
              </tbody>
            </CoarTable>
          </div>
          <p class="muted small note">Dasselbe Problem kommt höchstens einmal am Tag. Abgebrochene Läufe zählen nicht.</p>
        </section>
        <section class="panel">
          <header><h2>Zuletzt gemeldet</h2></header>
          <p v-if="!data.recent.length" class="muted note">Noch nichts.</p>
          <ul v-else>
            <li v-for="m in data.recent" :key="m.id">
              <CoarIcon :name="icons[m.kind]" size="s" :class="{ bad: m.kind === 'problem' }" />
              <details class="text"><summary>{{ m.title }}</summary><p class="message small">{{ m.text }}</p></details>
              <CoarTag v-if="m.state !== 'sent'" size="s" :variant="m.state === 'failed' ? 'error' : 'warning'">{{ m.state === 'failed' ? 'nicht angekommen' : 'wartet' }}</CoarTag>
              <span class="muted small">{{ m.channel }} · {{ when(m.at) }}</span>
            </li>
          </ul>
        </section>
      </template>
    </template>
  </div>
</template>

<style scoped>
.empty { padding: 20px; }
ul { list-style: none; margin: 0; padding: 0; }
li { display: flex; flex-wrap: wrap; align-items: center; gap: 8px 12px; padding: 12px 16px; border-top: 1px solid var(--coar-border-neutral-tertiary); }
.text { flex: 1 1 240px; min-width: 0; overflow-wrap: anywhere; }
.event { min-width: 220px; }
.note { padding: 12px 16px; }
summary { cursor: pointer; }
.message { padding-top: 6px; white-space: pre-wrap; }
</style>
