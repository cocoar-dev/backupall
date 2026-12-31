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
    <CoarSidebar :collapsed="collapsed" aria-label="Navigation">
      <template #header><strong class="brand">{{ collapsed ? 'b' : 'backupall' }}</strong></template>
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
.brand { padding: 6px 8px; font: 650 18px/1.4 var(--coar-font-family-title); letter-spacing: -0.02em; }
</style>
