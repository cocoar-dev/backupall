<script setup lang="ts">
import { CoarButton, CoarNotice, CoarOverlayHost, CoarSidebar, CoarSidebarItem, CoarSpinner } from '@cocoar/vue-ui';
import { onUnmounted, ref } from 'vue';
import { useRoute } from 'vue-router';
import { call, loadSession, overview, refresh, session } from './api';
import GateView from './views/GateView.vue';

const route = useRoute();
const pages = [
  { name: 'overview', label: 'Übersicht', icon: 'layout-dashboard' },
  { name: 'databases', label: 'Quellen', icon: 'database' },
  { name: 'schedules', label: 'Zeitpläne', icon: 'calendar-clock' },
  { name: 'runs', label: 'Verlauf', icon: 'history' },
  { name: 'restore', label: 'Wiederherstellen', icon: 'archive-restore' },
  { name: 'reports', label: 'Berichte', icon: 'chart-column' },
  { name: 'notifications', label: 'Meldungen', icon: 'bell' },
  { name: 'settings', label: 'Einstellungen', icon: 'settings' },
];
const narrow = matchMedia('(max-width: 900px)');
const collapsed = ref(narrow.matches);
narrow.addEventListener('change', () => (collapsed.value = narrow.matches));

const lost = ref(false);
let timer = 0;
async function poll() {
  if (session.state === 'ready' && !document.hidden) {
    try { await refresh(); lost.value = false; } catch { lost.value = session.state === 'ready'; }
  }
  timer = window.setTimeout(poll, overview.value?.running.length ? 1500 : 8000);
}
void loadSession().then(poll);
onUnmounted(() => clearTimeout(timer));

async function signOut() {
  await call('POST', '/logout');
  overview.value = null;
  session.state = 'signedOut';
}
</script>

<template>
  <div v-if="session.state === 'loading'" class="center"><CoarSpinner size="l" /></div>
  <div v-else-if="session.state === 'unreachable'" class="center">
    <div class="stack"><CoarNotice variant="error">Die App ist nicht erreichbar.</CoarNotice><CoarButton @click="loadSession">Neu versuchen</CoarButton></div>
  </div>
  <GateView v-else-if="session.state !== 'ready'" />
  <div v-else class="shell">
    <CoarSidebar variant="secondary" :collapsed="collapsed" aria-label="Navigation">
      <template #header><strong class="brand" :class="{ collapsed }"><svg viewBox="0 0 24 24" aria-hidden="true"><rect width="24" height="24" rx="6" /><path d="M6 7h12M6 12h8M6 17h4" stroke-width="2.4" /><path d="m14 17 2 2 4-4.5" stroke-width="2" /></svg><span :class="{ 'visually-hidden': collapsed }">backupall</span></strong></template>
      <CoarSidebarItem v-for="page in pages" :key="page.name" :label="page.label" :icon="page.icon" :to="{ name: page.name }" :active="route.name === page.name" />
      <template #footer><CoarSidebarItem label="Abmelden" icon="log-out" @click="signOut" /></template>
    </CoarSidebar>
    <main>
      <CoarNotice v-if="lost" variant="warning" placement="banner">Die App antwortet nicht. Die Anzeige ist nicht aktuell.</CoarNotice>
      <CoarNotice v-if="overview?.store.error" variant="error" placement="banner">{{ overview.store.error }}</CoarNotice>
      <RouterView v-if="overview" />
    </main>
  </div>
  <CoarOverlayHost />
</template>

<style scoped>
.shell { display: grid; grid-template-columns: auto minmax(0, 1fr); height: 100dvh; }
main { overflow-y: auto; }
.brand { display: flex; align-items: center; gap: 9px; padding: 6px 8px; font: 650 18px/1.4 var(--coar-font-family-title); letter-spacing: -0.02em; }
.collapsed { padding: 6px 0; }
.brand svg { flex: none; width: 24px; height: 24px; }
.brand rect { fill: var(--series-1); }
.brand path { fill: none; stroke: #fff; stroke-linecap: round; stroke-linejoin: round; }
</style>
