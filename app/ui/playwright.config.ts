import { defineConfig } from '@playwright/test';

export default defineConfig({
  testDir: 'e2e',
  timeout: 90_000,
  // The second file goes on with the app that the first one set up.
  workers: 1,
  expect: { timeout: 20_000 },
  // As on the NAS: an address without HTTPS, where the browser leaves out things that localhost has.
  use: { launchOptions: { args: ['--host-resolver-rules=MAP nas.test 127.0.0.1'] }, baseURL: process.env.BACKUPALL_URL, viewport: { width: 1360, height: 860 }, locale: 'de-AT', contextOptions: { reducedMotion: 'reduce' }, screenshot: 'only-on-failure', actionTimeout: 8_000 },
  reporter: 'list',
});
