import { createRouter, createWebHistory } from 'vue-router';
import DatabasesView from './views/DatabasesView.vue';
import NotificationsView from './views/NotificationsView.vue';
import OverviewView from './views/OverviewView.vue';
import ReportsView from './views/ReportsView.vue';
import RestoreView from './views/RestoreView.vue';
import RunsView from './views/RunsView.vue';
import SchedulesView from './views/SchedulesView.vue';
import SettingsView from './views/SettingsView.vue';

export const router = createRouter({
  history: createWebHistory(),
  routes: [
    { path: '/', name: 'overview', component: OverviewView },
    { path: '/quellen', name: 'databases', component: DatabasesView },
    { path: '/zeitplaene', name: 'schedules', component: SchedulesView },
    { path: '/verlauf', name: 'runs', component: RunsView },
    { path: '/wiederherstellen', name: 'restore', component: RestoreView },
    { path: '/meldungen', name: 'notifications', component: NotificationsView },
    { path: '/berichte/:month(\\d{4}-\\d{2})?', name: 'reports', component: ReportsView },
    { path: '/einstellungen', name: 'settings', component: SettingsView },
    { path: '/:rest(.*)', redirect: '/' },
  ],
});
