# Notfall: ein Backup ohne die App einspielen

## Eine Datenbank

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

## Dateien eines S3-Buckets

Gebraucht werden der ganze Ordner des Buckets, der aufgehobene Schlüssel, `age` und `jq`. Jeder Stand ist eine Liste (`objects.json.age`). Die Dateien selbst liegen verschlüsselt im Ordner `objects`, den alle Stände des Buckets gemeinsam nutzen.

```bash
cd <server>/<bucket>
age --decrypt --identity ~/backup.key <zeit>/objects.json.age |
  jq --raw-output '.[] | select(.key | endswith("/") | not) | .blob, .key' |
  while IFS= read -r blob && IFS= read -r key; do
    mkdir -p "$(dirname "$HOME/dateien/$key")"
    age --decrypt --identity ~/backup.key --output "$HOME/dateien/$key" "objects/${blob:0:2}/$blob.age"
  done
```

Danach liegt der Bucket als Ordner in `~/dateien` und lässt sich mit jedem S3-Werkzeug wieder hochladen. Größe, Prüfsumme und Dateityp jeder Datei stehen in der Liste.
