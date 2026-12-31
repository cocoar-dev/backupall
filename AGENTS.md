# Instructions for agents

backupall backs up and restores PostgreSQL databases. ASP.NET Core serves the API and the built Vue UI from one container.

- Code, identifiers and commit messages are English. The user interface, error messages for people and `docs/` are German.
- `./check` runs everything. The .NET tests need the tools of the image and run only in its stage `test`.
- **The folder of the backups is the truth.** `backup.json` is written last: a folder without it is the rest of a run that was cut off. The database of the app holds no list of backups.
- A backup counts only after it was read back. Old backups are removed only after a new one succeeded.
- A restore works in a database `backupall_new_<run>` and renames it at the end. Never drop or change the target before the new one is complete.
- The commands in `docs/notfall.md` are tested by `A_backup_can_be_restored_without_the_app`. Change both together.
- `app/ui/src/theme.css` is an export of the Theme Editor of `@cocoar/vue-ui` (preset `calm-workspace`). What the app adds belongs in `style.css`.
