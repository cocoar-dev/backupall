#!/bin/bash
# Runs the app as the user who owns the folders on the host. PostgreSQL refuses to run as root, and wants its user to
# have a name.
set -euo pipefail

if [[ "$PUID" == 0 ]]; then
  echo "PUID must not be 0: PostgreSQL does not run as root." >&2
  exit 1
fi
groupmod --non-unique --gid "$PGID" app
usermod --non-unique --uid "$PUID" --gid "$PGID" app
mkdir -p /data /backups /work
# Only the folders themselves: what is in them was written by the same user.
chown "$PUID:$PGID" /data /work
chmod 700 /data
if ! setpriv --reuid "$PUID" --regid "$PGID" --clear-groups test -w /backups; then
  echo "The user $PUID:$PGID may not write to /backups. Set PUID and PGID to the owner of the folder." >&2
  exit 1
fi
exec setpriv --reuid "$PUID" --regid "$PGID" --clear-groups env HOME=/data dotnet /app/Backupall.dll
