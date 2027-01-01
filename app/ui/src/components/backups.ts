import { useDialog } from '@cocoar/vue-ui';
import type { Backup } from '../api';
import { when } from '../format';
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
