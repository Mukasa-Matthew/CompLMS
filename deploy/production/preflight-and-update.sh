#!/usr/bin/env bash
# Read-only release checks before the existing backup-first update procedure.
set -euo pipefail
umask 077
export LC_ALL=C
cd "$(dirname "$0")"
[[ $(id -u) == 0 ]] || { echo 'Run as root.' >&2; exit 1; }
[[ -s ./known-migrations.txt && -s ./expected-current-dll.sha256 ]] || { echo 'Release preflight metadata is missing.' >&2; exit 1; }
expected=$(cat ./expected-current-dll.sha256)
actual=$(sha256sum /opt/labmonitor/LabMonitor.Server.dll | cut -d' ' -f1)
[[ $actual == "$expected" ]] || { echo 'The deployed application changed since the release was prepared; stop and review.' >&2; exit 1; }
temporary=$(mktemp -d)
trap 'rm -rf -- "$temporary"' EXIT
runuser -u postgres -- psql -XAtq -v ON_ERROR_STOP=1 -d labmonitor -c 'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY 1' > "$temporary/applied"
LC_ALL=C sort -u "$temporary/applied" -o "$temporary/applied"
LC_ALL=C sort -u ./known-migrations.txt > "$temporary/known"
comm -23 "$temporary/applied" "$temporary/known" > "$temporary/unknown"
if [[ -s "$temporary/unknown" ]]; then
  echo 'The database contains migrations not present in this release; stop and review:' >&2
  cat "$temporary/unknown" >&2
  exit 1
fi
echo 'Pending migrations:'
comm -13 "$temporary/applied" "$temporary/known"
echo 'Starting the backup-first update procedure.'
bash ./update.sh
