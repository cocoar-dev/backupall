# backupall

Sichert PostgreSQL-Datenbanken und spielt sie wieder ein. Man richtet nur den Server ein: Die Datenbanken findet die App selbst, und Regeln wie `modgud_*` nehmen auch künftige mit.

- [Betrieb](docs/betrieb.md): Installation auf dem NAS, Aktualisieren, was mitgesichert werden muss
- [Notfall](docs/notfall.md): ein Backup ohne die App einspielen

## Entwickeln

Braucht Docker, .NET 11 und Node mit pnpm.

| Befehl | Zweck |
| --- | --- |
| `./check` | Alle Tests: gegen echte PostgreSQL-Server 17, 18 und 19 und einmal durch die App im Browser |
| `docker build -f app/docker/Dockerfile -t backupall:local .` | Image bauen |
| `cd app/ui && pnpm dev` | Oberfläche allein, mit `BACKUPALL_URL` als Adresse einer laufenden App |
