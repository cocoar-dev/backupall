import { useDialog } from '@cocoar/vue-ui';
import { useRouter } from 'vue-router';
import { type Backup, call, useAction } from '../api';
import { count, size } from '../format';
import { total } from '../reports';
import BackupsDialog from './BackupsDialog.vue';

/** The way from a source over its backups to a restore. */
export function useBackups() {
  const dialog = useDialog();
  const router = useRouter();
  /** Of a bucket first the files are chosen. */
  const restore = (backups: Backup[]) => router.push({ name: 'restore', query: { stand: backups.map((b) => b.id), ...(backups[0]!.bucket ? {} : { schritt: 'ziel' }) } });
  async function openBackups(serverKey: string, database: string) {
    const chosen = await dialog.open<Backup>(BackupsDialog, { title: `Backups von ${database}`, size: 'xl' }, { serverKey, database }).result.catch(() => undefined);
    if (chosen) await restore([chosen]);
  }
  return { restore, openBackups };
}

/** Removes what is gone from its server, with all its backups. */
export function useRemoval() {
  const act = useAction();
  const dialog = useDialog();
  return async (serverKey: string, sources: { name: string; backups: number; backupSize: number }[]) => {
    const what = sources.length === 1 ? `„${sources[0]!.name}“` : `${sources.length} Quellen`;
    const backups = total(sources, (s) => s.backups);
    const message = backups ? `${count(backups, 'Backup wird', 'Backups werden')} vom NAS gelöscht (${size(total(sources, (s) => s.backupSize))}). Danach lässt sich ${what} nicht wiederherstellen.` : 'Es gibt dazu keine Backups.';
    const sure = await dialog.confirm({ title: `${what} entfernen?`, message, confirmText: 'Entfernen', cancelText: 'Abbrechen', confirmVariant: 'danger' }).result.catch(() => false);
    return sure && act(() => call('POST', '/sources/remove', { serverKey, databases: sources.map((s) => s.name) }), 'Entfernt.');
  };
}
