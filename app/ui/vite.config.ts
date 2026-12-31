import vue from '@vitejs/plugin-vue';
import { defineConfig } from 'vite';

export default defineConfig({
  plugins: [vue()],
  server: { proxy: { '/api': process.env.BACKUPALL_URL ?? 'http://localhost:8080' } },
  // The components choose their colours with light-dark(). What Vite writes for older browsers instead loses them.
  build: { cssTarget: ['chrome123', 'edge123', 'firefox120', 'safari17.5'] },
});
