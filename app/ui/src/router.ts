import { createRouter, createWebHistory } from 'vue-router';
import DatabasesView from './views/DatabasesView.vue';
import RunsView from './views/RunsView.vue';
import SchedulesView from './views/SchedulesView.vue';
import SettingsView from './views/SettingsView.vue';

export const router = createRouter({
  history: createWebHistory(),
  routes: [
    { path: '/', name: 'databases', component: DatabasesView },
    { path: '/zeitplaene', name: 'schedules', component: SchedulesView },
    { path: '/verlauf', name: 'runs', component: RunsView },
    { path: '/einstellungen', name: 'settings', component: SettingsView },
    { path: '/:rest(.*)', redirect: '/' },
  ],
});
