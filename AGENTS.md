# Instructions for agents

backupall backs up and restores PostgreSQL databases and the buckets of S3 servers. ASP.NET Core serves the API and the built Vue UI from one container.

- Code, identifiers and commit messages are English. The user interface, error messages for people and `docs/` are German.
- The repository is public: no real addresses, names of servers or databases, credentials or personal data, in tests and commit messages either. Use `192.0.2.x` and `example.org`.
- `./check` runs everything side by side, as CI does. `./check dotnet` runs one part: `scripts` (shellcheck, actionlint), `audit`, `dotnet`, `ui` (types and build) or `image` (the final image and the walk through the browser). The .NET tests need the tools of the image and run only in its stage `test`. In a second worktree set `NAME=<name>` for images of its own.
- **The folder of the backups is the truth.** `backup.json` is written last: a folder without it is the rest of a run that was cut off. The database of the app holds no list of backups.
- A backup counts only after it was read back. Old backups are removed only after a new one succeeded.
- A restore works in a database `backupall_new_<run>` and renames it at the end. Never drop or change the target before the new one is complete.
- A bucket takes the place of a database everywhere: `Server.Kind` says which. The states of a bucket share their files in `<server>/<bucket>/objects`. `Catalog.RemoveUnused` is the only place that removes them, and it keeps everything when the list of a state is missing.
- A restore into a bucket never deletes, and replaces only when asked to and after a backup.
- The commands in `docs/notfall.md` are tested by `A_backup_can_be_restored_without_the_app` and `A_bucket_can_be_restored_without_the_app`. Change both together.
- `app/ui/src/theme.css` is an export of the Theme Editor of `@cocoar/vue-ui` (preset `calm-workspace`). What the app adds belongs in `style.css`.

## Releases

- A tag `v<version>` on `main` releases that version: `release.yml` builds and tests the image, pushes it to `ghcr.io/cocoar-dev/backupall` as `<version>` and `latest` (`staging` for a prerelease such as `v0.1.0-alpha.1`), and writes the notes. The tag is the version, nothing in the repository stores it. Never push one without an explicit request.
- The title of a pull request, or the subject of a direct commit, becomes a line of the notes. Its first word decides the heading: `Breaking Change`, `Add`, `Fix`, `Enhance` or `Refactor`, `Update dependencies`; for the inside of the repository `Add`, `Fix` or `Update` followed by `ci`, `docs` or `tests`. Anything else lands under Misc.
