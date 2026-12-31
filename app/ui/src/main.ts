import '@cocoar/vue-ui/fonts/compact';
import '@cocoar/vue-ui/styles';
import { createCoarLocalization } from '@cocoar/vue-localization';
import { CoarIconMapSource, CoarIconPlugin, CoarOverlayPlugin } from '@cocoar/vue-ui';
import { createApp } from 'vue';
import App from './App.vue';
import { router } from './router';
import './theme.css';
import './style.css';

const files = import.meta.glob<string>(
  '/node_modules/lucide-static/icons/{database,calendar-clock,history,settings,play,pause,refresh-cw,plus,trash-2,pencil,archive-restore,server,shield-check,shield-alert,key-round,log-out,log-in,list-filter,ban,arrow-up,arrow-down,hard-drive,x,bell,house,mail,webhook,send,check,triangle-alert,layout-dashboard,chart-column,circle-check,circle-x,clock,clock-alert,minus,arrow-left,printer,download,folder-open}.svg',
  { eager: true, query: '?raw', import: 'default' },
);
const icons = Object.fromEntries(Object.entries(files).map(([path, svg]) => [path.slice(path.lastIndexOf('/') + 1, -4), svg.slice(svg.indexOf('<svg'))]));

const dark = matchMedia('(prefers-color-scheme: dark)');
const applyScheme = () => document.documentElement.classList.toggle('dark-mode', dark.matches);
dark.addEventListener('change', applyScheme);
applyScheme();
document.documentElement.classList.add('coar-theme--backupall');

createApp(App)
  .use(createCoarLocalization({ defaultLanguage: 'de' }))
  .use(CoarIconPlugin, { sources: [{ key: 'lucide', source: new CoarIconMapSource(icons) }] })
  .use(CoarOverlayPlugin)
  .use(router)
  .mount('#app');
