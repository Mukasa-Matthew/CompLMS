#!/usr/bin/env bash
# Return LabMonitor to the state saved by update.sh.
# Usage: sudo bash rollback.sh /var/backups/labmonitor-update.<timestamp> [--restore-database]
# Without --restore-database the database is kept: LabMonitor migrations only add nullable
# columns, so the previous build runs on the newer schema. Use the flag only if the data is wrong.
set -euo pipefail
umask 077

fail() { echo "ERROR: $*" >&2; exit 1; }

[[ $(id -u) == 0 ]] || fail 'Run as root: sudo bash rollback.sh <backup-dir> [--restore-database]'
backup=${1:-}
restore_database=false
case ${2:-} in
  '') ;;
  --restore-database) restore_database=true ;;
  *) fail "Unknown option: $2" ;;
esac
[[ -n $backup && -d $backup/opt/labmonitor && -d $backup/etc/labmonitor ]] \
  || fail 'Give the backup directory printed by update.sh, e.g. /var/backups/labmonitor-update.20261211T120000Z'

dump=''
if $restore_database; then
  dump=$(cat "$backup/database-dump.txt")
  [[ -s $dump ]] || fail "Database dump not found: $dump"
  pg_restore --list "$dump" > /dev/null || fail "Database dump is not readable: $dump"
fi

systemctl stop labmonitor.service

rm -rf /opt/labmonitor
cp -a "$backup/opt/labmonitor" /opt/labmonitor
rm -rf /etc/labmonitor
cp -a "$backup/etc/labmonitor" /etc/labmonitor

if $restore_database; then
  echo "Restoring database from $dump"
  # The dump is readable only by root, so it is passed to pg_restore on standard input.
  runuser -u postgres -- pg_restore --clean --if-exists --dbname=labmonitor < "$dump"
fi

systemctl start labmonitor.service
curl --retry 15 --retry-connrefused --retry-delay 2 --fail --silent --show-error http://127.0.0.1:5080/healthz
echo
curl --fail --silent --show-error --cacert /etc/labmonitor/tls/server.crt \
  --connect-to 196.43.140.132:6700:127.0.0.1:6700 https://196.43.140.132:6700/healthz
echo
echo "Rollback complete from $backup. Health checks passed."
