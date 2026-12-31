import { expect, test } from '@playwright/test';

/** Goes through the app as somebody does who sets it up. tests/e2e.sh starts what it needs. */
test('from the setup to a restored database', async ({ page }) => {
  const pictures = 'test-results/pictures';
  const errors: string[] = [];
  page.on('pageerror', (e) => errors.push(String(e)));
  const dialog = page.getByRole('dialog');
  const row = (name: string) => page.getByTestId(`db-${name}`);

  await page.goto('/');
  await page.getByLabel('Passwort', { exact: true }).fill('ein langes passwort');
  await page.getByLabel('Passwort wiederholen').fill('ein langes passwort');
  await page.getByRole('button', { name: 'Einrichten' }).click();
  await expect(page.getByTestId('key')).toContainText('AGE-SECRET-KEY-');
  await expect(page.getByRole('button', { name: 'Weiter' })).toBeDisabled();
  await page.getByText('außerhalb des NAS gespeichert').click();
  await page.getByRole('button', { name: 'Weiter' }).click();

  await page.getByRole('button', { name: 'Quelle hinzufügen' }).click();
  await dialog.getByLabel('Name', { exact: true }).fill('Prod');
  await dialog.getByLabel('Adresse').fill('quelle');
  await dialog.getByLabel('Passwort', { exact: true }).fill('falsch');
  await dialog.getByRole('button', { name: 'Verbindung testen' }).click();
  await expect(dialog.getByText('Der Server lehnt ab')).toBeVisible();
  await dialog.getByLabel('Passwort', { exact: true }).fill('geheim');
  await dialog.getByRole('button', { name: 'Verbindung testen' }).click();
  await expect(dialog.getByText(/PostgreSQL 18\.\S+, 5 Datenbanken/)).toBeVisible();
  await dialog.getByRole('button', { name: 'Speichern' }).click();
  await expect(row('shelf')).toContainText('nicht gesichert');

  await page.getByRole('button', { name: 'Regeln' }).click();
  await dialog.getByLabel('Muster').fill('modgud_*');
  await expect(dialog.getByTestId('hits')).toContainText('3 Treffer: modgud_kunde1, modgud_system, modgud_test');
  await page.screenshot({ path: `${pictures}/regeln.png` });
  await dialog.getByRole('button', { name: 'Speichern' }).click();
  await expect(row('modgud_system')).toContainText('Nächtlich · modgud_*');

  await expect(row('modgud_test').getByRole('checkbox', { name: 'modgud_test auswählen' })).toHaveCount(1);
  await row('modgud_test').locator('.check .coar-checkbox-box').click();
  await page.getByRole('button', { name: 'Ausnehmen' }).click();
  await expect(row('modgud_test')).toContainText('ausgenommen');

  await page.getByRole('link', { name: 'Zeitpläne' }).click();
  await page.getByRole('button', { name: 'Bearbeiten' }).click();
  await dialog.getByRole('button', { name: 'Wöchentlich' }).click();
  await dialog.getByRole('button', { name: 'Do', exact: true }).click();
  await dialog.getByLabel('Uhrzeit 1').fill('04:30');
  await expect(dialog.getByTestId('next-runs')).toContainText('04:30');
  await page.screenshot({ path: `${pictures}/zeitplan.png` });
  await dialog.getByRole('button', { name: 'Speichern' }).click();
  await expect(page.getByText('Mo, Do um 04:30')).toBeVisible();
  await page.getByRole('button', { name: 'Jetzt sichern' }).click();

  await page.getByRole('link', { name: 'Quellen' }).click();
  for (const name of ['modgud_system', 'modgud_kunde1']) await expect(row(name).getByRole('button', { name: '1 Backup' })).toBeVisible();
  await expect(row('modgud_test').getByRole('button', { name: /Backup/ })).toHaveCount(0);
  await page.screenshot({ path: `${pictures}/datenbanken.png` });

  await row('modgud_system').getByRole('button', { name: '1 Backup' }).click();
  await dialog.getByRole('button', { name: 'Jetzt proben' }).click();
  await expect(dialog.getByText('geprüft')).toBeVisible({ timeout: 60_000 });
  await page.screenshot({ path: `${pictures}/backups.png` });
  await dialog.getByRole('button', { name: 'Wiederherstellen' }).click();
  await dialog.getByLabel(/^Zieldatenbank/).fill('kopie');
  await dialog.getByRole('button', { name: 'Wiederherstellen' }).click();
  await page.getByRole('link', { name: 'Verlauf' }).click();
  await expect(page.getByTestId('run-restore-kopie')).toContainText('fertig');

  // Over an existing database, only after its name was typed.
  await page.getByRole('link', { name: 'Quellen' }).click();
  await row('modgud_system').getByRole('button', { name: '1 Backup' }).click();
  await dialog.getByRole('button', { name: 'Wiederherstellen' }).click();
  await dialog.getByLabel(/^Zieldatenbank/).fill('kopie');
  const overwrite = dialog.getByRole('button', { name: 'Überschreiben' });
  await expect(overwrite).toBeDisabled();
  await dialog.getByLabel(/^Zum Überschreiben/).fill('kopie');
  await page.screenshot({ path: `${pictures}/restore.png` });
  await overwrite.click();
  await page.getByRole('link', { name: 'Verlauf' }).click();
  await expect(page.getByText('„kopie“ auf Prod ist ersetzt.')).toBeVisible();
  await page.screenshot({ path: `${pictures}/verlauf.png` });

  await page.getByRole('link', { name: 'Einstellungen' }).click();
  await page.getByText('Regelmäßiger Probe-Restore').click();
  await expect(page.getByTestId('next-runs')).toContainText('10:00');
  await page.getByRole('button', { name: 'Speichern' }).click();
  await expect(page.getByText('Einstellungen gespeichert.')).toBeVisible();
  await page.screenshot({ path: `${pictures}/einstellungen.png` });

  // The app itself plays the service that takes the messages.
  await page.getByRole('link', { name: 'Meldungen' }).click();
  await page.getByRole('button', { name: 'Kanal hinzufügen' }).click();
  await dialog.getByRole('button', { name: 'Webhook' }).click();
  await dialog.getByLabel('Adresse').fill('http://127.0.0.1:8080/api/gibt-es-nicht');
  await dialog.getByRole('button', { name: 'Testen' }).click();
  await expect(dialog.getByText(/antwortet mit dem Fehler/)).toBeVisible();
  await dialog.getByLabel('Adresse').fill('http://127.0.0.1:8080/api/logout');
  await dialog.getByRole('button', { name: 'Testen' }).click();
  await expect(dialog.getByText('Die Testmeldung ist verschickt.')).toBeVisible();
  await page.screenshot({ path: `${pictures}/kanal.png` });
  await dialog.getByRole('button', { name: 'Speichern' }).click();
  await expect(page.getByTestId('channel-Webhook')).toContainText('an 127.0.0.1:8080');
  await page.getByTestId('channel-Webhook').getByRole('button', { name: 'Testen' }).click();
  await expect(page.getByTestId('channel-Webhook')).toContainText('Zuletzt angekommen');
  await page.screenshot({ path: `${pictures}/meldungen.png` });

  await page.setViewportSize({ width: 390, height: 800 });
  await page.goto('/');
  await expect(row('modgud_system')).toBeVisible();
  expect(await page.locator('main').evaluate((m) => m.scrollWidth - m.clientWidth)).toBe(0);
  await expect(row('kopie')).toBeVisible();
  await page.screenshot({ path: `${pictures}/schmal.png` });
  await page.getByRole('menuitem', { name: 'Abmelden' }).click();
  await expect(page.getByRole('button', { name: 'Anmelden' })).toBeVisible();
  expect(errors).toEqual([]);
});
