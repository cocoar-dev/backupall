import { useDialog } from '@cocoar/vue-ui';
import { type Backup, call, useAction } from '../api';
import { count, size, when } from '../format';
import { total } from '../reports';
import BackupsDialog from './BackupsDialog.vue';
import BucketFilesDialog from './BucketFilesDialog.vue';
import RestoreDialog from './RestoreDialog.vue';

/** The way from a source over its backups to a restore. */
export function useBackups() {
  const dialog = useDialog();
  const restore = (backups: Backup[]) => dialog.open(RestoreDialog, { title: 'Wiederherstellen', closeOnBackdropClick: false }, { backups });
  async function openBackups(serverKey: string, database: string) {
    const chosen = await dialog.open<Backup>(BackupsDialog, { title: `Backups von ${database}`, size: 'xl' }, { serverKey, database }).result.catch(() => undefined);
    if (chosen?.bucket) dialog.open(BucketFilesDialog, { title: `${database}, Stand ${when(chosen.createdAt)}`, size: 'xl', closeOnBackdropClick: false }, { backup: chosen });
    else if (chosen) restore([chosen]);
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
