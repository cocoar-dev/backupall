import { readFile } from 'node:fs/promises';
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

  await expect(page.getByRole('heading', { name: 'Was soll gesichert werden?' })).toBeVisible();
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
  await expect(page.getByRole('region', { name: 'Nicht gesichert' })).toContainText('4 Datenbanken');
  await page.getByRole('link', { name: 'Quellen' }).click();
  await expect(row('shelf')).toContainText('nicht gesichert');

  await page.getByRole('button', { name: 'Regeln' }).click();
  await dialog.getByLabel('Muster').fill('crm_*');
  await expect(dialog.getByTestId('hits')).toContainText('3 Treffer: crm_kunde1, crm_system, crm_test');
  await page.screenshot({ path: `${pictures}/regeln.png` });
  await dialog.getByRole('button', { name: 'Speichern' }).click();
  await expect(row('crm_system')).toContainText('Nächtlich · crm_*');

  await expect(row('crm_test').getByRole('checkbox', { name: 'crm_test auswählen' })).toHaveCount(1);
  await row('crm_test').locator('.check .coar-checkbox-box').click();
  await page.getByRole('button', { name: 'Ausnehmen' }).click();
  await expect(row('crm_test')).toContainText('ausgenommen');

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
  for (const name of ['crm_system', 'crm_kunde1']) await expect(row(name).getByRole('button', { name: '1 Backup' })).toBeVisible();
  await expect(row('crm_test').getByRole('button', { name: /Backup/ })).toHaveCount(0);
  await page.screenshot({ path: `${pictures}/datenbanken.png` });

  await row('crm_system').getByRole('button', { name: '1 Backup' }).click();
  await dialog.getByRole('button', { name: 'Jetzt proben' }).click();
  await expect(dialog.getByText('geprüft')).toBeVisible({ timeout: 60_000 });
  await page.screenshot({ path: `${pictures}/backups.png` });
  await dialog.getByRole('button', { name: 'Wiederherstellen' }).click();
  await expect(page.getByLabel('Name der neuen Datenbank')).toHaveValue(/^crm_system_\d{8}$/);
  await page.getByLabel('Name der neuen Datenbank').fill('kopie');
  await expect(page.getByText('Der Name kopie ist frei')).toBeVisible();
  await page.screenshot({ path: `${pictures}/restore-ziel.png` });
  await page.getByRole('button', { name: 'Als neue Datenbank einspielen' }).click();
  await expect(page.getByText('Wiederhergestellt als „kopie“ auf Prod.')).toBeVisible();
  await page.screenshot({ path: `${pictures}/restore-fertig.png` });

  // Over an existing database, only after its name was typed.
  await page.getByRole('link', { name: 'Wiederherstellen' }).click();
  await page.getByRole('combobox').click();
  await page.getByRole('option', { name: 'crm_system (Prod)' }).click();
  await expect(page.getByRole('radio', { name: /^heute/ })).toBeChecked();
  await expect(page.getByText('Probe-Restore bestanden')).toBeVisible();
  await page.screenshot({ path: `${pictures}/restore.png` });
  await page.getByRole('button', { name: 'Weiter' }).click();
  await page.getByText('Als Datei herunterladen').click();
  const [dump] = await Promise.all([page.waitForEvent('download'), page.getByRole('button', { name: 'Herunterladen' }).click()]);
  expect(dump.suggestedFilename()).toMatch(/^crm_system-.*\.dump$/);
  expect((await readFile(await dump.path())).subarray(0, 5).toString()).toBe('PGDMP');
  await page.screenshot({ path: `${pictures}/restore-datei.png` });
  await page.getByText('Eine bestehende ersetzen').click();
  await page.getByTestId('restore-item').getByRole('combobox').nth(1).click();
  await page.getByRole('option', { name: 'kopie' }).click();
  await page.getByRole('button', { name: 'Weiter zum Ersetzen' }).click();
  const overwrite = dialog.getByRole('button', { name: 'Ersetzen' });
  await expect(overwrite).toBeDisabled();
  await dialog.getByLabel(/^Zum Bestätigen/).fill('kopie');
  await page.screenshot({ path: `${pictures}/restore-ersetzen.png` });
  await overwrite.click();
  await expect(page.getByText('„kopie“ auf Prod ist ersetzt.')).toBeVisible();
  await page.getByRole('button', { name: 'Zum Verlauf' }).click();
  await expect(page.getByTestId('run-restore-kopie').first()).toContainText('fertig');
  await page.screenshot({ path: `${pictures}/verlauf.png` });

  await page.getByRole('link', { name: 'Berichte' }).click();
  await expect(page.getByText('100 %')).toBeVisible();
  await page.getByRole('region', { name: 'Größte Quellen' }).getByText('crm_system').waitFor();
  await page.screenshot({ path: `${pictures}/berichte.png` });
  await page.getByRole('link', { name: 'Monatsbericht' }).click();
  await expect(page.getByRole('heading', { level: 1 })).toContainText('alle Backups erfolgreich');
  const file = page.waitForEvent('download');
  await page.getByRole('link', { name: 'Läufe als CSV' }).click();
  expect((await file).suggestedFilename()).toMatch(/^backupall-.*\.csv$/);

  await page.getByRole('link', { name: 'Übersicht' }).click();
  await expect(page.getByText('2 von 2 gesicherten Quellen sind aktuell.')).toBeVisible();
  await expect(page.getByRole('region', { name: 'Nicht gesichert' })).toContainText('kopie und shelf');
  const shield = page.getByRole('region', { name: 'Schutz der Quellen' });
  await expect(shield).toContainText('Nächtlich, 2 Datenbanken');
  await expect(shield.locator('.strand .ok')).toHaveCount(1);
  const night = page.getByRole('region', { name: 'Letzte 24 Stunden' });
  await night.locator('[aria-roledescription]').focus();
  await page.keyboard.press('End');
  await expect(night.locator('.tip')).toContainText('fertig');
  await page.mouse.click(5, 5);
  await page.screenshot({ path: `${pictures}/uebersicht.png` });
  await page.getByRole('button', { name: 'Wiederherstellen' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Wiederherstellen' })).toBeVisible();

  // Several at once, from the sources.
  await page.getByRole('link', { name: 'Quellen' }).click();
  for (const name of ['crm_system', 'crm_kunde1']) await row(name).locator('.check .coar-checkbox-box').click();
  await page.getByRole('button', { name: 'Wiederherstellen…' }).click();
  await expect(page.getByRole('heading', { name: '2 Datenbanken wiederherstellen' })).toBeVisible();
  await expect(page.getByTestId('restore-item')).toHaveCount(2);
  await expect(page.getByRole('button', { name: 'Als neue Datenbanken einspielen' })).toBeEnabled();
  await page.screenshot({ path: `${pictures}/restore-mehrere.png` });
  await page.getByRole('link', { name: 'Übersicht' }).click();
  await page.getByRole('button', { name: 'Jetzt sichern' }).click();
  await dialog.getByRole('button', { name: 'Abbrechen' }).click();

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
  const over = () => page.locator('main').evaluate((m) => m.scrollWidth - m.clientWidth);
  for (const [path, seen] of [['/', 'Schutz der Quellen'], ['/berichte', 'Größte Quellen']] as const) {
    await page.goto(path);
    await expect(page.getByRole('heading', { name: seen })).toBeVisible();
    expect(await over()).toBe(0);
  }
  await page.goto('/quellen');
  await expect(row('crm_system')).toBeVisible();
  expect(await over()).toBe(0);
  await expect(row('kopie')).toBeVisible();
  await page.screenshot({ path: `${pictures}/schmal.png` });
  await page.getByRole('menuitem', { name: 'Abmelden' }).click();
  await expect(page.getByRole('button', { name: 'Anmelden' })).toBeVisible();
  expect(errors).toEqual([]);
});
