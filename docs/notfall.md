# Notfall: ein Backup ohne die App einspielen

Gebraucht werden der Ordner des Backups, der aufgehobene Schlüssel, [age](https://github.com/FiloSottile/age) und die Werkzeuge von PostgreSQL. Ihre Version muss mindestens die sein, die in `backup.json` unter `toolMajor` steht.

```bash
# Der Schlüssel, eine Zeile, die mit AGE-SECRET-KEY- beginnt
nano backup.key

cd <server>/<datenbank>/<zeit>
export PGHOST=<ziel> PGUSER=postgres

# Rollen samt Passwörtern. „already exists“ ist kein Problem.
age --decrypt --identity ~/backup.key roles.sql.age | psql --dbname=postgres

# Die Datenbank. Eigentümer, Sprache und Rechte der Datenbank selbst stehen in backup.json unter facts.
createdb --template=template0 <datenbank>
age --decrypt --identity ~/backup.key database.dump.age | pg_restore --exit-on-error --dbname=<datenbank>
```

Die Rollen stammen vom ganzen Server. Soll auf einem Ziel, das schon in Gebrauch ist, nur eine davon entstehen, zuerst mit `age --decrypt … > roles.sql` entschlüsseln und nur die passenden Zeilen ausführen: Die Datei setzt auch Passwörter vorhandener Rollen.
