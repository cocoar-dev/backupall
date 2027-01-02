import { readFile } from 'node:fs/promises';
import { expect, test } from '@playwright/test';

/** After app.spec.ts, which sets the app up. */
test('from a bucket to files that are put back', async ({ page }) => {
  const pictures = 'test-results/pictures';
  const errors: string[] = [];
  page.on('pageerror', (e) => errors.push(String(e)));
  const dialog = page.getByRole('dialog');
  const row = page.getByTestId('db-bilder');
  const line = (name: string) => dialog.getByRole('row').filter({ hasText: name });

  await page.goto('/');
  await page.getByLabel('Passwort', { exact: true }).fill('ein langes passwort');
  await page.getByRole('button', { name: 'Anmelden' }).click();
  await page.getByRole('link', { name: 'Quellen' }).click();
  await page.getByRole('button', { name: 'Quelle', exact: true }).click();
  await dialog.getByRole('button', { name: 'S3-Speicher' }).click();
  await dialog.getByLabel('Name', { exact: true }).fill('Ablage');
  await dialog.getByLabel('Adresse').fill('http://ablage:8333');
  await dialog.getByLabel('Zugangsschlüssel').fill('schluessel');
  await dialog.getByLabel('Geheimer Schlüssel', { exact: true }).fill('falsch');
  await dialog.getByRole('button', { name: 'Verbindung testen' }).click();
  await expect(dialog.getByText('geheime Schlüssel passt nicht')).toBeVisible();
  await dialog.getByLabel('Geheimer Schlüssel', { exact: true }).fill('geheim');
  await dialog.getByRole('button', { name: 'Verbindung testen' }).click();
  await expect(dialog.getByText('1 Bucket gefunden')).toBeVisible();
  await page.screenshot({ path: `${pictures}/s3-quelle.png` });
  await dialog.getByRole('button', { name: 'Speichern' }).click();

  await expect(row).toContainText('nicht gesichert');
  await expect(row).toContainText('111 B');
  const before = await row.boundingBox();
  await row.locator('.check .coar-checkbox-box').click();
  await expect(page.getByRole('toolbar')).toContainText('1 ausgewählt');
  expect(await row.boundingBox()).toEqual(before);
  await page.screenshot({ path: `${pictures}/s3-auswahl.png` });
  await page.getByRole('button', { name: 'Jetzt sichern' }).click();
  await expect(row).toContainText('4 Dateien');
  await page.screenshot({ path: `${pictures}/s3-buckets.png` });

  await row.getByRole('button', { name: '1 Stand' }).click();
  await dialog.getByRole('button', { name: 'Jetzt proben' }).click();
  await expect(dialog.getByText('geprüft')).toBeVisible();
  await page.screenshot({ path: `${pictures}/s3-staende.png` });
  await dialog.getByRole('button', { name: 'Dateien' }).click();
  await dialog.getByRole('button', { name: 'fotos/' }).click();
  const [download] = await Promise.all([page.waitForEvent('download'), line('Übersicht 1.txt').getByRole('button').click()]);
  expect(download.suggestedFilename()).toBe('Übersicht 1.txt');
  expect(await readFile(await download.path(), 'utf8')).toBe('Inhalt von fotos/Übersicht 1.txt');
  const [zip] = await Promise.all([page.waitForEvent('download'), dialog.getByRole('button', { name: 'Als ZIP' }).click()]);
  expect((await readFile(await zip.path())).includes(Buffer.from('fotos/2026/berg.jpg'))).toBe(true);
  await line('2026').locator('.check .coar-checkbox-box').click();
  await expect(dialog.getByText('2 Dateien,')).toBeVisible();
  await page.screenshot({ path: `${pictures}/s3-dateien.png` });
  await dialog.getByRole('button', { name: 'Zurücklegen…' }).click();
  await page.screenshot({ path: `${pictures}/s3-zurueck.png` });
  await dialog.getByRole('button', { name: 'Zurücklegen', exact: true }).click();
  await page.getByRole('link', { name: 'Verlauf' }).click();
  await expect(page.getByTestId('run-restore-bilder')).toContainText('2 Dateien nach bilder/restore-');

  await page.getByRole('link', { name: 'Berichte' }).click();
  await expect(page.locator('main')).toContainText('bilder');
  await page.screenshot({ path: `${pictures}/s3-berichte.png`, fullPage: true });
  await page.getByRole('link', { name: 'Übersicht' }).click();
  await expect(page.getByRole('region', { name: 'Schutz der Quellen' })).toBeVisible();
  await page.screenshot({ path: `${pictures}/s3-uebersicht.png`, fullPage: true });

  await page.setViewportSize({ width: 390, height: 800 });
  await page.getByRole('link', { name: 'Quellen' }).click();
  await expect(row).toBeVisible();
  // Only the content scrolls, not the page around it as well.
  expect(await page.evaluate(() => document.documentElement.scrollHeight - window.innerHeight)).toBe(0);
  await row.getByRole('button', { name: '1 Stand' }).click();
  await dialog.getByRole('button', { name: 'Dateien' }).click();
  await expect(line('logo.svg')).toBeVisible();
  await page.screenshot({ path: `${pictures}/s3-schmal.png` });

  // What has no server any more goes with all its backups.
  await page.setViewportSize({ width: 1360, height: 860 });
  await page.goto('/');
  await page.getByRole('link', { name: 'Quellen' }).click();
  await page.getByRole('button', { name: 'Ablage bearbeiten' }).click();
  await dialog.getByRole('button', { name: 'Entfernen' }).click();
  await dialog.filter({ hasText: 'Server entfernen?' }).getByRole('button', { name: 'Entfernen' }).click();
  await page.getByRole('button', { name: 'bilder entfernen' }).click();
  await expect(dialog.getByText('1 Backup wird vom NAS gelöscht')).toBeVisible();
  await page.screenshot({ path: `${pictures}/s3-entfernen.png` });
  await dialog.getByRole('button', { name: 'Entfernen' }).click();
  await expect(page.getByText('Nur noch als Backup')).toHaveCount(0);
  expect(errors).toEqual([]);
});
